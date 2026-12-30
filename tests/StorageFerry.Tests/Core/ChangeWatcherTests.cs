// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.ComponentModel;
using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The saves on the PC and the time of the next automatic synchronization (docs/rozbor_m4.md, 3.4; reference:
/// ChangeWatcherTests). The clock stands until the test moves it; the events come from the test, in the tests of the
/// real disk from Windows.
/// </summary>
public sealed class ChangeWatcherTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 13, 14, 20, 0, TimeSpan.Zero);
    private static readonly TimeSpan Delay = TimeSpan.FromMinutes(5);

    private readonly TempWorkspace _ws = new();
    private readonly ManualClock _clock = new(Start);
    private readonly FakeFolderWatchers _folders;
    private readonly List<DateTimeOffset> _elapsed = [];
    private readonly List<DateTimeOffset?> _announced = [];
    private readonly List<WatchFailure> _failed = [];
    private readonly string _working;
    private readonly string _pictures;

    public ChangeWatcherTests()
    {
        _folders = new FakeFolderWatchers(_ws);
        _working = Directory.CreateDirectory(Path.Combine(_ws.Pc, "Working")).FullName;
        _pictures = Directory.CreateDirectory(Path.Combine(_ws.Pc, "Originals")).FullName;
    }

    public void Dispose() => _ws.Dispose();

    private ChangeWatcher Create(bool realDisk = false)
    {
        var watcher = realDisk ? new ChangeWatcher(_clock) : new ChangeWatcher(_clock) { NewWatcher = _folders.Create };
        watcher.Elapsed += (_, _) => _elapsed.Add(_clock.GetUtcNow());
        watcher.NextChanged += (_, _) => _announced.Add(watcher.Next);
        watcher.Failed += (_, failure) => _failed.Add(failure);
        return watcher;
    }

    private WatchedFolder Working(params string[] files) => new(_working, files.ToHashSet(StringComparer.OrdinalIgnoreCase));

    private WatchedFolder Originals => new(_pictures, null);

    private string Picture(params string[] parts)
    {
        var path = Path.Combine([_pictures, .. parts]);
        TempWorkspace.WriteFile(path, "obrázek", Start.UtcDateTime);
        return Path.GetRelativePath(_pictures, path);
    }

    // ------------------------------------------------------------------ The timer

    [Fact]
    public void ASave_StartsTheSyncAfterTheDelay_Once()
    {
        using var watcher = Create();
        Assert.Empty(watcher.Watch([Working("Seznam.ods")], Delay));
        Assert.Null(watcher.Next);

        _folders.Of(_working).Save("Seznam.ods");

        Assert.Equal(Start + Delay, watcher.Next);
        _clock.Advance(Delay - TimeSpan.FromSeconds(1));
        Assert.Empty(_elapsed);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(new[] { Start + Delay }, _elapsed);
        Assert.Null(watcher.Next);
        Assert.Equal(new DateTimeOffset?[] { Start + Delay, null }, _announced);
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Single(_elapsed);
    }

    [Fact]
    public void EveryFurtherSave_PutsTheSyncOff()
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods")], Delay);

        for (var i = 0; i < 4; i++)
        {
            _folders.Of(_working).Save("Seznam.ods");
            _clock.Advance(TimeSpan.FromMinutes(3));
        }

        Assert.Empty(_elapsed);
        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(new[] { Start + TimeSpan.FromMinutes(14) }, _elapsed);
        Assert.Equal(4, watcher.Saves);
    }

    /// <summary>Several events of one save count, but they do not announce a new time each.</summary>
    [Fact]
    public void EventsOfOneSave_MoveTheTimeOnce()
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods")], Delay);

        for (var i = 0; i < 5; i++)
        {
            _folders.Of(_working).Save("Seznam.ods");
            _clock.Advance(TimeSpan.FromMilliseconds(100));
        }

        Assert.Equal(new DateTimeOffset?[] { Start + Delay }, _announced);
        Assert.Equal(5, watcher.Saves);
    }

    /// <summary>The window sets the time after the start and when the NAS did not answer; the last one counts.</summary>
    [Fact]
    public void Schedule_ReplacesTheTime()
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods")], Delay);
        _folders.Of(_working).Save("Seznam.ods");

        watcher.Schedule(TimeSpan.FromMinutes(1));

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(new[] { Start + TimeSpan.FromMinutes(1) }, _elapsed);
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Single(_elapsed);
    }

    [Fact]
    public void AfterASync_NothingWaits_UnlessSomethingWasSavedMeanwhile()
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods")], Delay);
        _folders.Of(_working).Save("Seznam.ods");

        var saves = watcher.Saves;
        watcher.CancelUnlessSavedSince(saves);
        Assert.Null(watcher.Next);
        Assert.Equal(0, _clock.WaitingTimers);

        _folders.Of(_working).Save("Seznam.ods");
        watcher.CancelUnlessSavedSince(saves);
        Assert.Equal(Start + Delay, watcher.Next);
    }

    [Fact]
    public void Stop_EndsTheWatchingAndTheTimer()
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods"), Originals], Delay);
        var old = _folders.Of(_working);
        old.Save("Seznam.ods");

        watcher.Stop();
        old.Save("Seznam.ods");

        Assert.Null(watcher.Next);
        Assert.Equal(0, _clock.WaitingTimers);
        Assert.Empty(watcher.WatchedFolders);
        Assert.All(_folders.All, folder => Assert.True(folder.IsDisposed));
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(_elapsed);
    }

    // ------------------------------------------------------------------ What counts as a save

    [Theory]
    [InlineData("Seznam.ods", true)]
    [InlineData("SEZNAM.ODS", true)]
    [InlineData("Jiný.ods", false)]
    [InlineData(".~lock.Seznam.ods#", false)]
    [InlineData("Seznam.ods.sf-3f9a1c2e.tmp", false)]
    public void InWorking_OnlyTheManagedFilesCount(string name, bool counts)
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods")], Delay);

        _folders.Of(_working).Save(name);

        Assert.Equal(counts ? 1 : 0, watcher.Saves);
    }

    /// <summary>LibreOffice and Excel save into a temporary file and rename it; a rename away from the name is no save.</summary>
    [Fact]
    public void InWorking_ARenameOntoTheFileCounts_AwayFromItDoesNot()
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods")], Delay);

        _folders.Of(_working).Rename("Seznam.ods", "Seznam stará.ods");
        Assert.Equal(0, watcher.Saves);
        _folders.Of(_working).Rename("lu1234abc.tmp", "Seznam.ods");
        Assert.Equal(1, watcher.Saves);
    }

    [Fact]
    public void InAManagedFolder_EveryFileCounts_AlsoInASubfolder()
    {
        using var watcher = Create();
        watcher.Watch([Originals], Delay);

        _folders.Of(_pictures).Create(Picture("A1.jpg"));
        _folders.Of(_pictures).Save(Picture("Romány", "2026", "A2.jpg"));
        _folders.Of(_pictures).Rename("x.tmp", Picture("A3.jpg"));

        Assert.Equal(3, watcher.Saves);
        Assert.True(_folders.Of(_pictures).IncludeSubdirectories);
    }

    /// <summary>What the synchronization leaves out must not put it off again and again (docs/rozbor_m3b.md, 4.3).</summary>
    [Fact]
    public void InAManagedFolder_LeftOutFilesDoNotCount()
    {
        using var watcher = Create();
        watcher.Watch([Originals], Delay);
        var folder = _folders.Of(_pictures);

        folder.Save(Picture("Thumbs.db"));
        folder.Create(Picture(".~lock.Seznam.ods#"));
        folder.Create(Picture("A1.jpg.sf-3f9a1c2e.tmp"));
        folder.Save(Picture(".wdmc", "A1.jpg"));
        var hidden = Picture("skrytý.jpg");
        File.SetAttributes(Path.Combine(_pictures, hidden), FileAttributes.Hidden);
        folder.Save(hidden);
        var inHidden = Picture("mezipaměť", "a.jpg");
        new DirectoryInfo(Path.Combine(_pictures, "mezipaměť")).Attributes |= FileAttributes.Hidden;
        folder.Save(inHidden);
        folder.Create("už zmizel.jpg");

        Assert.Equal(0, watcher.Saves);
    }

    /// <summary>Files that are never transferred (CLAUDE.md, rule 11); a folder "firma.com" is no program.</summary>
    [Fact]
    public void InAManagedFolder_FilesThatAreNotTransferredDoNotCount()
    {
        using var watcher = Create();
        watcher.Watch([Originals], Delay);
        var folder = _folders.Of(_pictures);

        folder.Save(Picture("nastroj.exe"));
        folder.Create(Picture("Výkres\u202Efdp.txt"));
        folder.Save(Picture("Sklep\u2067", "A1.jpg"));
        folder.Create("Sklep\u2067");
        Assert.Equal(0, watcher.Saves);

        folder.Save(Picture("firma.com", "A1.jpg"));
        folder.Create("firma.com");
        Assert.Equal(2, watcher.Saves);
    }

    /// <summary>A folder changes with every file in it, also with a lock; a new one may have been moved in with its files.</summary>
    [Fact]
    public void InAManagedFolder_ANewFolderCounts_AChangedOneDoesNot()
    {
        using var watcher = Create();
        watcher.Watch([Originals], Delay);
        Picture("Romány", "A1.jpg");

        _folders.Of(_pictures).Save("Romány");
        Assert.Equal(0, watcher.Saves);
        _folders.Of(_pictures).Create("Romány");
        _folders.Of(_pictures).Rename("Poezie", "Romány");
        Assert.Equal(2, watcher.Saves);
    }

    // ------------------------------------------------------------------ The watched folders

    [Fact]
    public void FoldersOf_AreWorkingAndTheManagedFoldersOfTheGroupsWithNas()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods", "Neaktivní.ods");
        group.Files[1].IsActive = false;
        group.ManagedFolders.Add(new ManagedFolder { Name = "Originals" });
        var withoutNas = _ws.CreateGroup("Kancelář", false, "Nabídky.ods");
        var onlyFolder = _ws.CreateGroup("Dílna", true);
        onlyFolder.ManagedFolders.Add(new ManagedFolder { Name = "Faktury" });
        var settings = TempWorkspace.CreateSettings(group, withoutNas, onlyFolder);

        var folders = ChangeWatcher.FoldersOf(settings);

        Assert.Equal(
            new[] { Path.Combine(group.PcRoot, "Working"), Path.Combine(group.PcRoot, "Originals"), Path.Combine(onlyFolder.PcRoot, "Faktury") },
            folders.Select(folder => folder.Path));
        Assert.Equal(new[] { "Seznam.ods" }, folders[0].FileNames);
        Assert.Null(folders[1].FileNames);

        settings.WorkingFoldersOnNas = true;
        Assert.Empty(ChangeWatcher.FoldersOf(settings));
    }

    /// <summary>A folder that is not there yet is no error; it is watched from the next time on.</summary>
    [Fact]
    public void AMissingFolder_IsWatchedWhenItExists()
    {
        using var watcher = Create();
        var missing = new WatchedFolder(Path.Combine(_ws.Pc, "Faktury"), null);

        Assert.Empty(watcher.Watch([Working("Seznam.ods"), missing], Delay));
        Assert.Equal(new[] { _working }, watcher.WatchedFolders);

        Directory.CreateDirectory(missing.Path);
        Assert.Empty(watcher.Watch([Working("Seznam.ods"), missing], Delay));
        Assert.Equal(new[] { _working, missing.Path }, watcher.WatchedFolders);
    }

    [Fact]
    public void AFolderThatCannotBeWatched_IsReported_TheOthersWork()
    {
        using var watcher = Create();
        _folders.Refused.Add(_pictures);

        var failure = Assert.Single(watcher.Watch([Originals, Working("Seznam.ods")], Delay));

        Assert.Equal(new WatchFailure(_pictures, FakeFolderWatchers.RefusedReason), failure);
        _folders.Of(_working).Save("Seznam.ods");
        Assert.Equal(1, watcher.Saves);
    }

    /// <summary>Watching the same folders again keeps the time of the next synchronization and ends the old watchers.</summary>
    [Fact]
    public void WatchedAgain_KeepsTheTime()
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods")], Delay);
        var old = _folders.Of(_working);
        old.Save("Seznam.ods");

        watcher.Watch([Working("Seznam.ods")], Delay);

        Assert.True(old.IsDisposed);
        Assert.NotSame(old, _folders.Of(_working));
        Assert.Equal(Start + Delay, watcher.Next);
    }

    // ------------------------------------------------------------------ Errors of the watching

    /// <summary>Windows lost events: something may have been saved, and the watcher goes on by itself.</summary>
    [Fact]
    public void LostEvents_CountAsASave()
    {
        using var watcher = Create();
        watcher.Watch([Originals], Delay);
        var folder = _folders.Of(_pictures);

        for (var i = 0; i < 3; i++)
            folder.Fail(new InternalBufferOverflowException());

        Assert.Equal(Start + Delay, watcher.Next);
        Assert.Same(folder, _folders.Of(_pictures));
        Assert.Empty(_failed);
    }

    [Fact]
    public void BrokenWatching_CountsAsASaveAndStartsAnew()
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods")], Delay);
        var broken = _folders.Of(_working);

        broken.Fail(new Win32Exception(64));

        Assert.Equal(Start + Delay, watcher.Next);
        Assert.True(broken.IsDisposed);
        Assert.NotSame(broken, _folders.Of(_working));
        _folders.Of(_working).Save("Seznam.ods");
        Assert.Equal(2, watcher.Saves);
        Assert.Empty(_failed);
    }

    /// <summary>It breaks again at once: given up with a report instead of starting anew for ever; later it may be renewed again.</summary>
    [Fact]
    public void WatchingThatBreaksAgain_IsGivenUp()
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods")], Delay);

        _folders.Of(_working).Fail(new Win32Exception(64));
        _clock.Advance(TimeSpan.FromMinutes(2));
        _folders.Of(_working).Fail(new Win32Exception(64));
        Assert.Empty(_failed);
        _clock.Advance(TimeSpan.FromSeconds(10));
        _folders.Of(_working).Fail(new Win32Exception(64));

        Assert.Equal(new WatchFailure(_working, new Win32Exception(64).Message), Assert.Single(_failed));
        Assert.Empty(watcher.WatchedFolders);
        Assert.Empty(watcher.Watch([Working("Seznam.ods")], Delay));
        Assert.Equal(new[] { _working }, watcher.WatchedFolders);
    }

    /// <summary>The disk was disconnected: the folder is not there, which is no failure; the save starts a synchronization that tells.</summary>
    [Fact]
    public void BrokenWatching_OfAFolderThatIsGone_IsNotReported()
    {
        using var watcher = Create();
        watcher.Watch([Working("Seznam.ods")], Delay);
        Directory.Delete(_working);

        _folders.Of(_working).Fail(new Win32Exception(5));

        Assert.Equal(Start + Delay, watcher.Next);
        Assert.Empty(watcher.WatchedFolders);
        Assert.Empty(_failed);
    }

    // ------------------------------------------------------------------ With the real events of Windows

    /// <summary>Reference: TrackedFileChange_RaisesEventAfterDelay, UntrackedFileChange_IsIgnored.</summary>
    [Theory]
    [InlineData("directly")]
    [InlineData("rename")]
    [InlineData("subfolder")]
    [InlineData("moved folder")]
    public void ARealSave_IsSeen(string how)
    {
        TempWorkspace.WriteFile(Path.Combine(_working, "Seznam.ods"), "v1", Start.UtcDateTime);
        Picture("Romány", "A1.jpg");
        var outside = Path.Combine(_ws.Pc, "Nové");
        TempWorkspace.WriteFile(Path.Combine(outside, "B1.jpg"), "obrázek", Start.UtcDateTime);
        using var watcher = Create(realDisk: true);
        Assert.Empty(watcher.Watch([Working("Seznam.ods"), Originals], Delay));
        File.WriteAllText(Path.Combine(_working, "jiný.txt"), "x");

        switch (how)
        {
            case "directly":
                File.WriteAllText(Path.Combine(_working, "Seznam.ods"), "v2");
                break;
            case "rename":
                File.WriteAllText(Path.Combine(_working, "lu1.tmp"), "v2");
                File.Move(Path.Combine(_working, "lu1.tmp"), Path.Combine(_working, "Seznam.ods"), overwrite: true);
                break;
            case "subfolder":
                File.WriteAllText(Path.Combine(_pictures, "Romány", "A1.jpg"), "v2");
                break;
            default:
                Directory.Move(outside, Path.Combine(_pictures, "Nové"));
                break;
        }

        // The clock stands here: Windows may still be delivering further events of the same save.
        Assert.True(SpinWait.SpinUntil(() => watcher.Next is not null, TimeSpan.FromSeconds(20)), "Uložení nepřišlo.");
        Assert.Equal(Start + Delay, watcher.Next);
    }

    /// <summary>
    /// The watched folder was renamed and a new one is at its path: Windows goes on with the renamed one without any
    /// error, so only watching anew – as before every synchronization – sees the saves in the new one.
    /// </summary>
    [Fact]
    public void ANewFolderAtTheSamePath_IsSeenAfterWatchingAnew()
    {
        using var watcher = Create(realDisk: true);
        watcher.Watch([Working("Seznam.ods")], Delay);
        Directory.Move(_working, _working + " stará");
        Directory.CreateDirectory(_working);
        watcher.Watch([Working("Seznam.ods")], Delay);

        File.WriteAllText(Path.Combine(_working, "Seznam.ods"), "v1");

        Assert.True(SpinWait.SpinUntil(() => watcher.Next is not null, TimeSpan.FromSeconds(20)), "Uložení nepřišlo.");
    }
}
