// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The section Nas of state.json (docs/rozbor_m4.md, 4): what it keeps, that it belongs to the path, and that a missing or
/// hand-edited section means no state.
/// </summary>
public sealed class NasSyncStateTests : IDisposable
{
    private static readonly DateTime Saved = new(2026, 12, 13, 13, 20, 5, DateTimeKind.Utc);
    private readonly TempWorkspace _ws = new();

    private AppDataStore Store => new(_ws.AppData);

    public void Dispose() => _ws.Dispose();

    private static NasCopyFacts Facts(string? hash = "9F") => new() { LastWriteUtc = Saved, Length = 48_213, Hash = hash };

    [Fact]
    public void RoundTrip_KeepsEverything()
    {
        var file = Guid.NewGuid();
        var folder = Guid.NewGuid();
        var state = new SyncStateData();
        state.Nas.LastSyncUtc = Saved;
        state.Nas.NotCopied = 2;
        state.Nas.UnavailableSinceUtc = Saved.AddMinutes(6);
        state.Nas.Record(file, FolderKind.Working, @"U:\UKÁZKA 1\Pracovní\Stav sklepu.ods", Facts());
        state.Nas.Record(file, FolderKind.Current, @"U:\UKÁZKA 1\Aktuální\Stav sklepu.ods", Facts(hash: null));
        state.Nas.GetFolder(folder, @"U:\UKÁZKA 1\Originals").Files[@"Sklep 2027\Román D1.jpg"] = Facts();
        Store.SaveState(state);

        var loaded = Store.LoadState(out var error, out var warning);

        Assert.Null(error);
        Assert.Null(warning);
        Assert.Contains("\"SchemaVersion\": 3", File.ReadAllText(Store.StatePath), StringComparison.Ordinal);
        Assert.Equal(Saved, loaded.Nas.LastSyncUtc);
        Assert.Equal(2, loaded.Nas.NotCopied);
        Assert.Equal(Saved.AddMinutes(6), loaded.Nas.UnavailableSinceUtc);
        var working = loaded.Nas.Find(file, FolderKind.Working, @"u:\ukázka 1\pracovní\stav sklepu.ods");
        Assert.NotNull(working);
        Assert.Equal((Saved, 48_213L, "9F"), (working.LastWriteUtc!.Value, working.Length!.Value, working.Hash));
        Assert.Null(loaded.Nas.Find(file, FolderKind.Current, @"U:\UKÁZKA 1\Aktuální\Stav sklepu.ods")!.Hash);
        Assert.NotNull(loaded.Nas.FindFolder(folder, @"U:\UKÁZKA 1\Originals")!.Find(@"SKLEP 2027\román d1.jpg"));
    }

    /// <summary>A state.json of 0.3.2 (also with the field of the reference) has no section Nas: no state, nothing is lost.</summary>
    [Fact]
    public void WithoutTheSection_ThereIsNoState()
    {
        var id = Guid.NewGuid();
        File.WriteAllText(Store.StatePath, $$"""{ "SchemaVersion": 3, "Files": { "{{id}}": { "BaseHash": "ABC", "LastNasSyncUtc": null } }, "Folders": {} }""");

        var state = Store.LoadState(out var error, out var warning);

        Assert.Null(error);
        Assert.Null(warning);
        Assert.Equal("ABC", state.Find(id)!.BaseHash);
        Assert.Null(state.Nas.LastSyncUtc);
        Assert.Empty(state.Nas.Files);
        Assert.Empty(state.Nas.Folders);
        Assert.Null(state.Nas.Find(id, FolderKind.Working, @"U:\UKÁZKA 1\Working\Stav.ods"));
    }

    /// <summary>With another root folder on the NAS or another name of the folder a copy is never compared with another place.</summary>
    [Fact]
    public void AnotherPath_HasNoState()
    {
        var file = Guid.NewGuid();
        var folder = Guid.NewGuid();
        var nas = new NasSyncState();
        nas.Record(file, FolderKind.Working, @"U:\UKÁZKA 1\Working\Stav.ods", Facts());
        nas.GetFolder(folder, @"U:\UKÁZKA 1\Originals").Files["Román A1.jpg"] = Facts();

        Assert.NotNull(nas.Find(file, FolderKind.Working, @"U:\UKÁZKA 1\Working\Stav.ods"));
        Assert.Null(nas.Find(file, FolderKind.Working, @"T:\UKÁZKA 1\Working\Stav.ods"));
        Assert.Null(nas.Find(file, FolderKind.Working, @"U:\UKÁZKA 1\Pracovní\Stav.ods"));
        Assert.Null(nas.Find(file, FolderKind.Current, @"U:\UKÁZKA 1\Working\Stav.ods"));
        Assert.Null(nas.Find(Guid.NewGuid(), FolderKind.Working, @"U:\UKÁZKA 1\Working\Stav.ods"));
        Assert.Null(nas.FindFolder(folder, @"T:\UKÁZKA 1\Originals"));
        Assert.Empty(nas.GetFolder(folder, @"T:\UKÁZKA 1\Originals").Files);
        Assert.Null(nas.FindFolder(folder, @"U:\UKÁZKA 1\Originals"));
    }

    [Fact]
    public void AnIncompleteRecord_CountsAsNone()
    {
        var file = Guid.NewGuid();
        var folder = Guid.NewGuid();
        var nas = new NasSyncState();
        nas.Record(file, FolderKind.Working, @"U:\Stav.ods", new NasCopyFacts { Length = 5, Hash = "9F" });
        nas.GetFolder(folder, @"U:\Originals").Files["Román A1.jpg"] = new NasCopyFacts { LastWriteUtc = Saved };

        Assert.Null(nas.Find(file, FolderKind.Working, @"U:\Stav.ods"));
        Assert.Null(nas.FindFolder(folder, @"U:\Originals")!.Find("Román A1.jpg"));
    }

    [Fact]
    public void TheRecordOfBackupFolders_IsRefused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new NasSyncState().Record(Guid.NewGuid(), FolderKind.Backup, @"U:\Stav.ods", Facts()));

    [Fact]
    public void FilesAndFoldersRemovedFromTheSettings_AreCleanedUp()
    {
        var kept = Guid.NewGuid();
        var keptFolder = Guid.NewGuid();
        var state = new SyncStateData();
        foreach (var id in new[] { kept, Guid.NewGuid() })
            state.Nas.Record(id, FolderKind.Working, @"U:\Stav.ods", Facts());
        foreach (var id in new[] { keptFolder, Guid.NewGuid() })
            state.Nas.GetFolder(id, @"U:\Originals");

        state.RemoveUnknown([kept, keptFolder]);

        Assert.Equal(kept, Assert.Single(state.Nas.Files).Key);
        Assert.Equal(keptFolder, Assert.Single(state.Nas.Folders).Key);
    }

    /// <summary>A section damaged by hand does not stop the application: null lists and entries are dropped.</summary>
    [Fact]
    public void AHandEditedSection_IsMadeSafe()
    {
        var file = Guid.NewGuid();
        var folder = Guid.NewGuid();
        File.WriteAllText(Store.StatePath, $$"""
            { "SchemaVersion": 3, "Nas": { "NotCopied": -3, "Files": { "{{file}}": null },
              "Folders": { "{{Guid.NewGuid()}}": null, "{{folder}}": { "Path": "U:\\Originals", "Files": { "Román A1.jpg": null, "román b1.jpg": { "Length": 1, "LastWriteUtc": "2026-12-13T13:20:05Z" } } } } } }
            """);

        var state = Store.LoadState(out var error, out _);

        Assert.Null(error);
        Assert.Equal(0, state.Nas.NotCopied);
        Assert.Empty(state.Nas.Files);
        var loaded = Assert.Single(state.Nas.Folders);
        Assert.Equal(folder, loaded.Key);
        Assert.NotNull(loaded.Value.Find("ROMÁN B1.jpg"));
        Assert.Single(loaded.Value.Files);
    }

    [Theory]
    [InlineData("""{ "SchemaVersion": 3, "Nas": null }""")]
    [InlineData("""{ "SchemaVersion": 3, "Nas": { "Files": null, "Folders": null } }""")]
    public void ANullSection_IsNoState(string json)
    {
        File.WriteAllText(Store.StatePath, json);

        var state = Store.LoadState(out var error, out _);

        Assert.Null(error);
        Assert.Empty(state.Nas.Files);
        Assert.Empty(state.Nas.Folders);
    }
}
