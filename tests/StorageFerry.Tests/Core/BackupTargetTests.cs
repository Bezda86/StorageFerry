// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Security.Cryptography;
using System.Text;
using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>The same backup is never stored twice, another content gets " (2)" (docs/rozbor_m1b.md 7.2).</summary>
public sealed class BackupTargetTests : IDisposable
{
    private const string Name = "Seznam 2026-11-25-16-50.ods";

    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private string Backup => Path.Combine(_ws.Pc, "Záloha");

    [Fact]
    public async Task MissingFolder_GivesTheNameAndCreatesNothing()
    {
        var result = await ResolveAsync("obsah");

        Assert.Equal(Path.Combine(Backup, Name), result.Path);
        Assert.False(result.AlreadyThere);
        Assert.False(Directory.Exists(Backup));
    }

    [Fact]
    public async Task EmptyFolder_GivesTheName()
    {
        Directory.CreateDirectory(Backup);

        var result = await ResolveAsync("obsah");

        Assert.Equal(Path.Combine(Backup, Name), result.Path);
        Assert.False(result.AlreadyThere);
    }

    [Fact]
    public async Task SameContent_IsAlreadyThere()
    {
        Write(Name, "obsah");

        var result = await ResolveAsync("obsah");

        Assert.Equal(Path.Combine(Backup, Name), result.Path);
        Assert.True(result.AlreadyThere);
    }

    [Fact]
    public async Task OtherContent_GetsNumberTwo()
    {
        Write(Name, "starší obsah");

        var result = await ResolveAsync("obsah");

        Assert.Equal(Path.Combine(Backup, "Seznam 2026-11-25-16-50 (2).ods"), result.Path);
        Assert.False(result.AlreadyThere);
    }

    [Fact]
    public async Task SameSizeOtherContent_GetsNumberTwo()
    {
        Write(Name, "obsah A");

        var result = await ResolveAsync("obsah B");

        Assert.Equal(Path.Combine(Backup, "Seznam 2026-11-25-16-50 (2).ods"), result.Path);
        Assert.False(result.AlreadyThere);
    }

    [Fact]
    public async Task SameContentInNumberTwo_IsAlreadyThere()
    {
        Write(Name, "první");
        Write("Seznam 2026-11-25-16-50 (2).ods", "obsah");

        var result = await ResolveAsync("obsah");

        Assert.Equal(Path.Combine(Backup, "Seznam 2026-11-25-16-50 (2).ods"), result.Path);
        Assert.True(result.AlreadyThere);
    }

    [Fact]
    public async Task OtherContentInNumberTwo_GetsNumberThree()
    {
        Write(Name, "první");
        Write("Seznam 2026-11-25-16-50 (2).ods", "druhý");

        var result = await ResolveAsync("obsah");

        Assert.Equal(Path.Combine(Backup, "Seznam 2026-11-25-16-50 (3).ods"), result.Path);
        Assert.False(result.AlreadyThere);
    }

    [Fact]
    public async Task FolderOfTheSameName_IsSkipped()
    {
        Directory.CreateDirectory(Path.Combine(Backup, Name));

        var result = await ResolveAsync("obsah");

        Assert.Equal(Path.Combine(Backup, "Seznam 2026-11-25-16-50 (2).ods"), result.Path);
    }

    [Fact]
    public async Task CandidateOpenWithSharedWrite_IsRead()
    {
        Write(Name, "obsah");
        // Like a file open in another program that lets others read and write.
        await using var open = new FileStream(Path.Combine(Backup, Name), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var result = await ResolveAsync("obsah");

        Assert.True(result.AlreadyThere);
    }

    [Fact]
    public async Task CandidateThatCannotBeRead_IsNotTakenAndNotOverwritten()
    {
        Write(Name, "obsah");
        await using var locked = new FileStream(Path.Combine(Backup, Name), FileMode.Open, FileAccess.Read, FileShare.None);

        var result = await ResolveAsync("obsah");

        Assert.Equal(Path.Combine(Backup, "Seznam 2026-11-25-16-50 (2).ods"), result.Path);
        Assert.False(result.AlreadyThere);
    }

    private Task<BackupTargetResult> ResolveAsync(string content) =>
        BackupTarget.ResolveAsync(Backup, Name, Encoding.UTF8.GetByteCount(content), Hash(content), TestContext.Current.CancellationToken);

    private void Write(string name, string content) => TempWorkspace.WriteFile(Path.Combine(Backup, name), content);

    private static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
