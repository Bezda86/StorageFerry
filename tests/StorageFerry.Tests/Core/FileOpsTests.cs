// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>Checks of folders with a time limit (CLAUDE.md, rule 6).</summary>
public sealed class FileOpsTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    [Fact]
    public async Task DirectoryExistsAsync_ExistingFolder_IsTrue() =>
        Assert.True(await FileOps.DirectoryExistsAsync(_ws.Server, TimeSpan.FromSeconds(5)));

    [Fact]
    public async Task DirectoryExistsAsync_MissingFolder_IsFalse() =>
        Assert.False(await FileOps.DirectoryExistsAsync(Path.Combine(_ws.Server, "chybí"), TimeSpan.FromSeconds(5)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task DirectoryExistsAsync_NoPath_IsFalse(string? path) =>
        Assert.False(await FileOps.DirectoryExistsAsync(path, TimeSpan.FromSeconds(5)));

    [Fact]
    public async Task DirectoryExistsAsync_PathThatHangs_IsFalseWithinTheLimit()
    {
        using var release = new ManualResetEventSlim();
        var stopwatch = Stopwatch.StartNew();

        var exists = await FileOps.DirectoryExistsAsync(@"\\server\Sklep", TimeSpan.FromMilliseconds(200), _ =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return true;
        });

        stopwatch.Stop();
        release.Set();
        Assert.False(exists);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"The check waited {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task DirectoryExistsAsync_CheckThatFails_IsFalse() =>
        Assert.False(await FileOps.DirectoryExistsAsync(@"\\server\Sklep", TimeSpan.FromSeconds(5), _ => throw new IOException("Network")));

    [Fact]
    public async Task ProbeDirectoryAsync_ExistingAndMissingFolder()
    {
        Assert.Equal(DirectoryState.Exists, await FileOps.ProbeDirectoryAsync(_ws.Pc, TimeSpan.FromSeconds(5)));
        Assert.Equal(DirectoryState.Missing, await FileOps.ProbeDirectoryAsync(Path.Combine(_ws.Pc, "chybí"), TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ProbeDirectoryAsync_PathThatHangs_IsUnavailableWithinTheLimit()
    {
        using var release = new ManualResetEventSlim();
        var stopwatch = Stopwatch.StartNew();

        var state = await FileOps.ProbeDirectoryAsync(@"\\server\Sklep\UKÁZKA 1", TimeSpan.FromMilliseconds(200), _ =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return true;
        });

        stopwatch.Stop();
        release.Set();
        Assert.Equal(DirectoryState.Unavailable, state);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"The check waited {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task ProbeDirectoryAsync_CheckThatFails_IsUnavailable() =>
        Assert.Equal(DirectoryState.Unavailable, await FileOps.ProbeDirectoryAsync(@"\\server\Sklep", TimeSpan.FromSeconds(5), _ => throw new IOException("Network")));

    [Fact]
    public void OpenShared_OthersCanStillWriteAndDeleteTheFile()
    {
        var path = Path.Combine(_ws.Server, "Seznam.ods");
        File.WriteAllText(path, "obsah");

        using (var reading = FileOps.OpenShared(path))
        {
            // A colleague saves and LibreOffice replaces the file while StorageFerry reads it (CLAUDE.md, rule 4).
            using (var writing = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                writing.WriteByte((byte)'X');
            File.Delete(path);
            Assert.True(reading.CanRead);
        }

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ReadAllBytesShared_ReadsAtMostTheLimit()
    {
        var path = Path.Combine(_ws.Server, ".~lock.Seznam.ods#");
        File.WriteAllText(path, "0123456789");

        Assert.Equal("0123", Encoding.ASCII.GetString(FileOps.ReadAllBytesShared(path, 4)));
        Assert.Equal("0123456789", Encoding.ASCII.GetString(FileOps.ReadAllBytesShared(path, 1000)));
    }

    // ---------- Attributes without the content (docs/rozbor_m3.md, 22.4) ----------

    [Fact]
    public void ReadAttributes_SizeAndTimeAsFileInfo()
    {
        var path = Path.Combine(_ws.Server, ".~lock.Seznam.ods#");
        File.WriteAllText(path, "Kája Novák,jnovak,PC-SKLEP,08.12.2026 07:45,file:///C:/Users/jnovak;");
        var time = new DateTime(2026, 12, 8, 6, 45, 12, 345, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, time);

        Assert.Equal(new FileFacts(true, new FileInfo(path).Length, time), FileOps.ReadAttributes(path));
    }

    [Fact]
    public void ReadAttributes_MissingFileOrFolder_IsMissing()
    {
        Assert.Equal(FileFacts.Missing, FileOps.ReadAttributes(Path.Combine(_ws.Server, ".~lock.Seznam.ods#")));
        Assert.Equal(FileFacts.Missing, FileOps.ReadAttributes(Path.Combine(_ws.Server, "chybí", ".~lock.Seznam.ods#")));
    }

    [Fact]
    public void ReadAttributes_FileHeldAloneByAnotherProgram_IsRead()
    {
        // The open only for the attributes reads no data and does not count for sharing.
        var path = Path.Combine(_ws.Server, "~$Karty.xlsx");
        File.WriteAllText(path, "Kája");
        var length = new FileInfo(path).Length;
        using var alone = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(length, FileOps.ReadAttributes(path).Length);
    }

    [Fact]
    public void OpenAttributes_BlocksNobody()
    {
        var path = Path.Combine(_ws.Server, ".~lock.Seznam.ods#");
        File.WriteAllText(path, "zámek");

        using var attributes = FileOps.OpenAttributes(path);
        Assert.NotNull(attributes);

        // While it is open, another program opens the lock alone, and LibreOffice deletes it and creates it again
        // (CLAUDE.md, rule 4; docs/rozbor_m3.md, 22.2).
        using (var alone = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            alone.WriteByte((byte)'!');
        File.Move(path, path + ".old");
        File.Delete(path + ".old");
        File.WriteAllText(path, "nový zámek");

        Assert.Equal("nový zámek", File.ReadAllText(path));
    }

    [Fact]
    public void ReadAttributes_LongPath_IsFound()
    {
        // Without the prefix \\?\ Windows would answer "path not found" and a lock in a deep folder would be overlooked.
        var folder = _ws.Server;
        while (folder.Length < 280)
            folder = Path.Combine(folder, new string('d', 40));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, ".~lock.Seznam.ods#");
        File.WriteAllText(path, "zámek");

        Assert.Equal(new FileInfo(path).Length, FileOps.ReadAttributes(path).Length);
        Assert.Equal(FileFacts.Missing, FileOps.ReadAttributes(Path.Combine(folder, "~$Seznam.ods")));
    }

    [Theory]
    [InlineData(@"C:\Data\Seznam.ods", @"C:\Data\Seznam.ods")]
    [InlineData(@"\\server\firma\UKÁZKA 1\Seznam.ods", @"\\server\firma\UKÁZKA 1\Seznam.ods")]
    [InlineData(@"\\?\C:\Data\Seznam.ods", @"\\?\C:\Data\Seznam.ods")]
    public void ExtendedPath_ShortPathStays(string path, string expected) =>
        Assert.Equal(expected, FileOps.ExtendedPath(path));

    [Fact]
    public void ExtendedPath_LongPathGetsThePrefix()
    {
        var tail = string.Join('\\', Enumerable.Repeat(new string('d', 40), 7)) + @"\.~lock.Seznam.ods#";

        Assert.Equal(@"\\?\C:\Data\" + tail, FileOps.ExtendedPath(@"C:\Data\" + tail));
        Assert.Equal(@"\\?\UNC\server\firma\" + tail, FileOps.ExtendedPath(@"\\server\firma\" + tail));
    }

    [Fact]
    public void ReadAttributes_FolderOfTheName_IsAccessDenied()
    {
        var path = Path.Combine(_ws.Server, ".~lock.Seznam.ods#");
        Directory.CreateDirectory(path);

        Assert.Throws<UnauthorizedAccessException>(() => FileOps.ReadAttributes(path));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1999, true)]
    [InlineData(-1999, true)]
    [InlineData(2000, false)]
    [InlineData(3_600_000, false)]
    public void TimesEqual_WithinTwoSeconds(int milliseconds, bool expected)
    {
        var time = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);

        Assert.Equal(expected, FileOps.TimesEqual(time, time.AddMilliseconds(milliseconds)));
    }

    [Fact]
    public async Task WithTimeoutAsync_ReturnsTheResult() =>
        Assert.Equal(42, await FileOps.WithTimeoutAsync(() => 42, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

    [Fact]
    public async Task WithTimeoutAsync_ReadThatHangs_EndsWithinTheLimit()
    {
        using var release = new ManualResetEventSlim();
        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() => FileOps.WithTimeoutAsync(() =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return 1;
        }, TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken));

        stopwatch.Stop();
        release.Set();
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"The read waited {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task WithTimeoutAsync_ErrorOfTheReadComesOut() =>
        await Assert.ThrowsAsync<IOException>(() => FileOps.WithTimeoutAsync<int>(() => throw new IOException("Network"), TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

    [Fact]
    public async Task ComputeHashAsync_IsSha256OfContentAndReadsFileOpenByOthers()
    {
        var path = Path.Combine(_ws.Server, "Seznam.ods");
        File.WriteAllText(path, "obsah");
        // Like a colleague who has the file open for writing and lets others read it (CLAUDE.md, rule 4).
        await using var open = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        var hash = await FileOps.ComputeHashAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("obsah"))), hash);
    }
}
