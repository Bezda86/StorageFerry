// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using System.Text.Json;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The whole synchronization to the NAS (docs/rozbor_m4.md, 3, 8, 9, 10 and 11): when it does not run at all, the check of
/// the root folder right before the first write, a NAS that is off or stops answering, and what the log shows for each
/// trigger. The comparison is in <see cref="NasCompareTests"/>, the copies in <see cref="NasSyncTests"/>.
/// </summary>
public sealed class NasSyncRunTests : IDisposable
{
    private const string Stav = "Stav sklepu.ods";
    private const string Vydej = "Měsíční přehled 2026-11.ods";
    private const string NasOff = @"\\NAS\Prace";
    private readonly NasFixture _fx = new(Stav, Vydej);

    public void Dispose() => _fx.Dispose();

    private static string Format(string text, params object?[] arguments) => TextFormat.Format(text, arguments);

    private string Copied(string parts, string name = "Stav sklepu", string? root = null) =>
        "Success: " + Format(Strings.Log_NasCopied, name, parts, root ?? _fx.Group.NasRoot);

    private static string Done(int done, int skipped = 0, int failed = 0, bool automatic = false)
    {
        var summary = new OperationSummary { Done = done, Skipped = skipped, Failed = failed };
        return summary.Level + ": " + Format(automatic ? Strings.Log_NasAutoSyncDone : Strings.Log_NasSyncDone, summary.Text);
    }

    private static string Locked(string name = "Stav sklepu") =>
        "Warning: " + Format(Strings.Log_NasNotCopied, name, "Working", Format(Strings.Reason_NasCopyLocked, ".~lock.Stav sklepu.ods#"));

    private string LogFile => File.Exists(_fx.LogPath) ? File.ReadAllText(_fx.LogPath) : string.Empty;

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    /// <summary>The NAS \\NAS\Prace as a switch: off it does not exist, on it is the folder of the workspace.</summary>
    private static Func<string, bool> Switch(Func<bool> isOn) =>
        path => path.StartsWith(NasOff, StringComparison.OrdinalIgnoreCase) ? isOn() : Directory.Exists(path);

    // ------------------------------------------------------------------ When it does not run (8)

    /// <summary>In the temporary mode the service itself refuses, whatever is in the settings: no read, no write, no line.</summary>
    [Fact]
    public async Task InTheTemporaryMode_NothingIsReadOrWritten()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.Settings.WorkingFoldersOnNas = true;
        _fx.Settings.AutoSyncToNas = true;
        using var reader = new HangingCheckReader();
        var probed = new ConcurrentQueue<string>();
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc, _fx.Ws.Nas, _fx.Ws.Server);
        var state = JsonSerializer.Serialize(_fx.State);

        foreach (var trigger in Enum.GetValues<NasSyncTrigger>())
        {
            var result = await _fx.SyncAsync(trigger, _fx.Service(reader, exists: path => { probed.Enqueue(path); return true; }));
            Assert.Equal(NasSyncOutcome.NotUsed, result.Outcome);
        }

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc, _fx.Ws.Nas, _fx.Ws.Server));
        Assert.Equal(state, JsonSerializer.Serialize(_fx.State));
        Assert.Empty(probed);
        Assert.Empty(reader.Read);
        Assert.Empty(_fx.Points);
        Assert.Empty(_fx.Entries);
        Assert.Equal(0, _fx.Saves);
        Assert.Empty(LogFile);
    }

    [Fact]
    public async Task WithoutAGroupOnNas_NothingHappens()
    {
        _fx.Group.NasRoot = "  ";

        Assert.Equal(NasSyncOutcome.NotUsed, (await _fx.SyncAsync()).Outcome);
        Assert.Empty(_fx.Entries);
        Assert.Equal(0, _fx.Saves);
    }

    /// <summary>
    /// Settings the window would refuse – a damaged settings.json with one name for Working and Backup (docs/bezpecnost.md,
    /// finding 9): not even a comparison, with a button and by itself; the automatic one says it once.
    /// </summary>
    [Fact]
    public async Task WithSettingsTheWindowWouldRefuse_NothingIsReadOrWritten()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.Settings.FolderNames = FolderNames.Defaults(AppLanguage.English);
        _fx.Settings.FolderNames.Backup = _fx.Settings.FolderNames.Working;
        using var reader = new HangingCheckReader();
        var probed = new ConcurrentQueue<string>();
        var service = _fx.Service(reader, exists: path => { probed.Enqueue(path); return true; });
        var line = "Error: " + Format(Strings.Log_OperationNotStarted, OperationFixture.SameNamesError);

        foreach (var (trigger, lines) in new[] { (NasSyncTrigger.Automatic, 1), (NasSyncTrigger.Automatic, 0), (NasSyncTrigger.Manual, 1) })
        {
            var result = await _fx.SyncAsync(trigger, service);
            Assert.Equal((NasSyncOutcome.NotStarted, true), (result.Outcome, result.Summary.NotStarted));
            Assert.Equal(Enumerable.Repeat(line, lines), _fx.TakeLog());
        }

        Assert.Empty(probed);
        Assert.Empty(reader.Read);
        Assert.Empty(_fx.FilesOnNas());
        Assert.Equal((0, null), (_fx.Saves, _fx.State.Nas.LastSyncUtc));
    }

    // ------------------------------------------------------------------ The root folder on the NAS (11)

    /// <summary>
    /// The drive letter was mapped to the company server after the settings had been saved: before the first write the
    /// synchronization ends with an error and nothing is written to any NAS.
    /// </summary>
    [Fact]
    public async Task ARootFolderOnTheCompanyServer_NothingIsWritten()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        var other = _fx.AddGroup("Dílna", null, "Měsíční přehled.xlsx");
        TempWorkspace.WriteFile(Path.Combine(other.PcRoot, "Working", "Měsíční přehled.xlsx"), "přehled");
        var letter = _fx.Ws.Root[..1];
        _fx.Drives.Network(letter, @"\\server\Sklep");
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc, _fx.Ws.Nas, _fx.Ws.Server);

        var result = await _fx.SyncAsync();

        Assert.Equal(NasSyncOutcome.NotStarted, result.Outcome);
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc, _fx.Ws.Nas, _fx.Ws.Server));
        var error = Format(Strings.Settings_Error_NasRootOnServer, "UKÁZKA 1", _fx.Group.NasRoot, "server", "UKÁZKA 1");
        Assert.Equal("Error: " + Format(Strings.Log_OperationNotStarted, error), _fx.TakeLog()[0]);
        Assert.Null(_fx.State.Nas.LastSyncUtc);
        Assert.Equal(0, _fx.Saves);
    }

    /// <summary>Mapped elsewhere between the comparison and the first write: the check comes right before the write.</summary>
    [Fact]
    public async Task TheCheckComesAfterTheComparison()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.NasRootCheck)
                _fx.Drives.Network(_fx.Ws.Root[..1], null);
        };

        Assert.Equal(NasSyncOutcome.NotStarted, (await _fx.SyncAsync()).Outcome);
        Assert.False(Directory.Exists(_fx.Group.NasRoot));
    }

    /// <summary>With nothing to copy nothing is written, so there is nothing to check.</summary>
    [Fact]
    public async Task WithNothingToCopy_TheRootFolderIsNotChecked()
    {
        _fx.Synced("Working", Stav, "1.8");
        _fx.Drives.Network(_fx.Ws.Root[..1], @"\\server\Sklep");

        Assert.Equal(NasSyncOutcome.Finished, (await _fx.SyncAsync()).Outcome);
        Assert.Equal(0, _fx.Drives.UncQueries);
    }

    /// <summary>A typing error in the path: the group is skipped with an error and no folder is created; the others are copied.</summary>
    [Fact]
    public async Task AMissingFolderAboveTheRootFolder_SkipsOnlyThatGroup()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        var revize = _fx.AddGroup("Revize", Path.Combine(_fx.Ws.Nas, "překlep", "Revize"), "Revize.ods");
        TempWorkspace.WriteFile(Path.Combine(revize.PcRoot, "Working", "Revize.ods"), "revize");

        await _fx.SyncAsync();

        Assert.False(Directory.Exists(Path.Combine(_fx.Ws.Nas, "překlep")));
        Assert.Equal("1.8", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Equal(
            new[] { Copied("Working"), "Error: " + Format(Strings.Log_NasParentMissing, "Revize", Path.Combine(_fx.Ws.Nas, "překlep")), Done(1, failed: 1) },
            _fx.TakeLog().TakeLast(3));
        Assert.Equal(1, _fx.State.Nas.NotCopied);
        Assert.NotNull(_fx.State.Nas.LastSyncUtc);
    }

    /// <summary>The folder above the root folder disappears after the comparison: Windows refuses the new folder, nothing is created.</summary>
    [Fact]
    public async Task TheFolderAboveTheRootFolder_IsNeverCreated()
    {
        var parent = Path.Combine(_fx.Ws.Nas, "Prace");
        Directory.CreateDirectory(parent);
        _fx.Group.NasRoot = Path.Combine(parent, "UKÁZKA 1");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.NasFolder)
                Directory.Delete(parent);
        };

        var result = await _fx.SyncAsync();

        Assert.Equal(1, result.Summary.Failed);
        Assert.False(Directory.Exists(parent));
    }

    // ------------------------------------------------------------------ NAS that does not answer (9)

    /// <summary>The NAS is off: one warning, nothing written, the last synchronization stays; the files for another NAS are copied.</summary>
    [Fact]
    public async Task NasOff_IsOneWarning_AndAnotherNasGoesOn()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.State.Nas.LastSyncUtc = NasFixture.Earlier;
        _fx.State.Nas.NotCopied = 2;
        foreach (var name in new[] { "Dílna", "Revize" })
        {
            var group = _fx.AddGroup(name, $@"{NasOff}\{name}", name + ".ods");
            TempWorkspace.WriteFile(Path.Combine(group.PcRoot, "Working", name + ".ods"), name);
        }

        var result = await _fx.SyncAsync(service: _fx.Service(exists: Switch(() => false)));

        Assert.Equal(NasSyncOutcome.NasUnavailable, result.Outcome);
        Assert.Equal(new[] { new UnavailableRoot(NasOff, RootPlace.Nas, StoppedAnswering: false) }, result.UnavailableRoots);
        Assert.Equal("1.8", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Equal(new[] { Copied("Working"), "Warning: " + Format(Strings.Log_NasUnavailable, NasOff, 5), Done(1) }, _fx.TakeLog().TakeLast(3));
        Assert.Equal((NasFixture.Earlier, 2), (_fx.State.Nas.LastSyncUtc, _fx.State.Nas.NotCopied));
        Assert.NotNull(_fx.State.Nas.UnavailableSinceUtc);
    }

    /// <summary>The time of the first failed attempt stays until a synchronization finishes.</summary>
    [Fact]
    public async Task NasOff_KeepsSinceWhen_AndAFinishedSyncClearsIt()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        var on = false;
        var root = ReachabilityCache.RootOf(_fx.Group.NasRoot)!;
        bool Exists(string path) => (on || !string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) && Directory.Exists(path);
        var first = new DateTimeOffset(2026, 12, 13, 13, 26, 0, TimeSpan.Zero);

        await _fx.SyncAsync(service: _fx.Service(exists: Exists, clock: new FixedClock(first)));
        await _fx.SyncAsync(service: _fx.Service(exists: Exists, clock: new FixedClock(first.AddMinutes(5))));
        Assert.Equal(first.UtcDateTime, _fx.State.Nas.UnavailableSinceUtc);
        Assert.Null(_fx.State.Nas.LastSyncUtc);
        Assert.Equal(2, _fx.Saves);

        on = true;
        await _fx.SyncAsync(service: _fx.Service(exists: Exists, clock: new FixedClock(first.AddMinutes(10))));

        Assert.Null(_fx.State.Nas.UnavailableSinceUtc);
        Assert.Equal(first.AddMinutes(10).UtcDateTime, _fx.State.Nas.LastSyncUtc);
        Assert.Equal("1.8", File.ReadAllText(_fx.Nas("Working", Stav)));
    }

    /// <summary>
    /// The NAS goes away in the middle: what is copied is valid, the copy in progress changes nothing, the rest is left out
    /// with one line – and the next synchronization copies exactly what is missing.
    /// </summary>
    [Fact]
    public async Task NasStopsAnswering_TheRestIsLeftOut_AndTheNextSyncCopiesExactlyThat()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPc(@"Working\Měsíční přehled 2026-11.ods", "přehled");
        _fx.OnPc(@"Current\Stav sklepu.ods", "1.7");
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.6");
        var gone = false;
        _fx.OnPoint = (point, path) =>
        {
            if (point != OperationPoint.NasVerify || !path.Contains("přehled", StringComparison.Ordinal))
                return;
            gone = true;
            throw new NoProgressException(path, TimeSpan.FromSeconds(30));
        };
        var service = _fx.Service(exists: path => !gone && Directory.Exists(path));

        var result = await _fx.SyncAsync(service: service);

        var root = ReachabilityCache.RootOf(_fx.Group.NasRoot)!;
        Assert.Equal(NasSyncOutcome.NasUnavailable, result.Outcome);
        Assert.Equal(new[] { new UnavailableRoot(root, RootPlace.Nas, StoppedAnswering: true) }, result.UnavailableRoots);
        Assert.Equal(new[] { @"Working\Stav sklepu.ods" }, _fx.FilesOnNas().Keys);
        Assert.Equal(new[] { Copied("Working"), "Warning: " + Format(Strings.Log_NasStoppedAnswering, root), Done(1) }, _fx.TakeLog().TakeLast(3));
        Assert.Null(_fx.State.Nas.LastSyncUtc);
        Assert.NotNull(_fx.State.Nas.Find(_fx.File(Stav).Id, FolderKind.Working, _fx.Nas("Working", Stav)));

        gone = false;
        _fx.OnPoint = null;
        _fx.Points.Clear();
        await _fx.SyncAsync(service: service);

        Assert.Equal(new[] { _fx.Nas("Working", Vydej), _fx.Nas("Current", Stav) }, _fx.Points.Where(point => point.Point == OperationPoint.NasRename).Select(point => point.Path));
        Assert.Equal(4, _fx.FilesOnNas().Count);
        Assert.Equal(NasSyncOutcome.Finished, (await _fx.SyncAsync(service: service)).Outcome);
    }

    /// <summary>A read right before the overwrite that does not answer in time, while the NAS answers again: only that copy is skipped.</summary>
    [Fact]
    public async Task AReadOverItsLimit_SkipsTheCopyWithTheReason()
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        _fx.OnPc(@"Working\Měsíční přehled 2026-11.ods", "přehled");
        using var reader = new SlowFreshReader(_fx.Nas("Working", Stav));

        var result = await _fx.SyncAsync(service: _fx.Service(readTimeout: TimeSpan.FromSeconds(2), freshReader: reader));

        Assert.Equal((1, 1), (result.Summary.Done, result.Summary.Failed));
        Assert.Equal(NasSyncOutcome.Finished, result.Outcome);
        Assert.Equal("1.7", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Contains("Error: " + Format(Strings.Log_NasNotCopied, "Stav sklepu", "Working", Format(Strings.Reason_NoProgress, 2)), _fx.TakeLog());
        Assert.Empty(_fx.TempFilesLeft());
    }

    /// <summary>The folders on the PC stop answering (a disconnected disk): the group ends with one error, it is not the NAS.</summary>
    [Fact]
    public async Task PcStopsAnswering_IsAnErrorOfTheGroup()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPc(@"Working\Měsíční přehled 2026-11.ods", "přehled");
        var pcGone = false;
        var root = ReachabilityCache.RootOf(_fx.Group.PcRoot)!;
        var checks = 0;
        _fx.OnPoint = (point, _) =>
        {
            if (point != OperationPoint.NasReadPc)
                return;
            pcGone = true;
            throw new IOException("zařízení není připraveno");
        };

        // PC and NAS share the disk of the tests: after the error the NAS is checked first and answers, then the PC does not.
        var result = await _fx.SyncAsync(service: _fx.Service(exists: path =>
            !(pcGone && string.Equals(path, root, StringComparison.OrdinalIgnoreCase) && Interlocked.Increment(ref checks) > 1) && Directory.Exists(path)));

        Assert.Equal(NasSyncOutcome.Finished, result.Outcome);
        var reason = Format(Strings.Check_WorkingFoldersUnavailable_Disk, _fx.Group.PcRoot, 5);
        Assert.Equal(new[] { "Error: " + Format(Strings.Log_NasNotCopied, "UKÁZKA 1", _fx.Group.PcRoot, reason), Done(0, failed: 1) }, _fx.TakeLog().TakeLast(2));
        Assert.Empty(_fx.FilesOnNas());
        Assert.Equal(1, _fx.State.Nas.NotCopied);
    }

    [Fact]
    public async Task Progress_FirstTheComparison_ThenTheCopies()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPc(@"Current\Stav sklepu.ods", "1.8");
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.6");
        _fx.OnBoth(@"Working\Měsíční přehled 2026-11.ods", "převezme se");
        var reports = new List<NasSyncProgress>();

        await _fx.Service().SyncAsync(_fx.Settings, _fx.State, _fx.Drives, _fx.Log, _fx.SaveState, NasSyncTrigger.Manual, new DirectProgress<NasSyncProgress>(reports.Add), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(
            new[]
            {
                new NasSyncProgress(NasSyncPhase.Comparing, 1, 2), new NasSyncProgress(NasSyncPhase.Comparing, 2, 2),
                new NasSyncProgress(NasSyncPhase.Copying, 1, 3), new NasSyncProgress(NasSyncPhase.Copying, 2, 3), new NasSyncProgress(NasSyncPhase.Copying, 3, 3),
            },
            reports);
    }

    [Fact]
    public async Task OldTemporaryFiles_AreReturnedForTheLog_AndStay()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnNas(@"Working\Stav sklepu.ods.sf-0a1b2c3d.tmp", "rozepsaný", DateTime.UtcNow.AddMinutes(-20));
        _fx.OnNas(@"Working\Stav sklepu.ods.sf-0a1b2c3e.tmp", "právě se píše", DateTime.UtcNow);

        var result = await _fx.SyncAsync();

        var folder = Assert.Single(result.LeftoverTemps);
        Assert.Equal((_fx.Nas("Working"), "Stav sklepu.ods.sf-0a1b2c3d.tmp"), (folder.Folder, Assert.Single(folder.Files)));
        Assert.Equal(2, _fx.TempFilesLeft().Count);
    }

    // ------------------------------------------------------------------ The log by the trigger (10)

    /// <summary>After a download or an upload: what was copied and every problem, but no answer when there is nothing to say.</summary>
    [Fact]
    public async Task AfterAnOperation_NothingToCopyIsSilent_ProblemsAreAlwaysShown()
    {
        _fx.Synced("Working", Stav, "1.7");
        File.Delete(_fx.Pc("Working", Stav));
        await _fx.SyncAsync(NasSyncTrigger.AfterOperation);
        Assert.Empty(_fx.TakeLog());

        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        TempWorkspace.CreateLibreOfficeLock(_fx.Nas("Working", Stav), "Karel", "NOTEBOOK");
        foreach (var _ in new[] { 1, 2 })
        {
            await _fx.SyncAsync(NasSyncTrigger.AfterOperation);
            Assert.Equal(new[] { Locked(), Done(0, skipped: 1) }, _fx.TakeLog());
        }
    }

    /// <summary>The automatic one shows a problem once while the application runs – log.txt has it every time – and the summary only with a copy.</summary>
    [Fact]
    public async Task Automatic_ShowsAProblemOnce_AndTheSummaryOnlyWithACopy()
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        TempWorkspace.CreateLibreOfficeLock(_fx.Nas("Working", Stav), "Karel", "NOTEBOOK");

        await _fx.SyncAsync(NasSyncTrigger.Automatic);
        Assert.Equal(new[] { Locked() }, _fx.TakeLog());

        await _fx.SyncAsync(NasSyncTrigger.Automatic);
        Assert.Empty(_fx.TakeLog());
        Assert.Equal(2, Count(LogFile, Locked()["Warning: ".Length..]));

        _fx.OnPc(@"Working\Měsíční přehled 2026-11.ods", "přehled");
        await _fx.SyncAsync(NasSyncTrigger.Automatic);
        Assert.Equal(new[] { Copied("Working", "Měsíční přehled 2026-11"), Done(1, skipped: 1, automatic: true) }, _fx.TakeLog());

        // The button shows it again; another problem of the same file is shown by the automatic one too.
        await _fx.SyncAsync();
        Assert.Equal(new[] { Locked(), Done(0, skipped: 1) }, _fx.TakeLog());
        File.Delete(_fx.Nas("Working", ".~lock.Stav sklepu.ods#"));
        using (new FileStream(_fx.Nas("Working", Stav), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            await _fx.SyncAsync(NasSyncTrigger.Automatic);
        Assert.Equal(new[] { "Warning: " + Format(Strings.Log_NasNotCopied, "Stav sklepu", "Working", Strings.Reason_TargetInUse) }, _fx.TakeLog());
    }

    [Fact]
    public async Task Automatic_WithNothingToCopy_IsSilent()
    {
        _fx.Synced("Working", Stav, "1.8");
        _fx.Synced("Working", Vydej, "přehled");
        File.Delete(_fx.Pc("Working", Vydej));

        await _fx.SyncAsync(NasSyncTrigger.Automatic);

        Assert.Empty(_fx.Entries);
        Assert.Empty(LogFile);
        Assert.NotNull(_fx.State.Nas.LastSyncUtc);
    }

    /// <summary>The NAS is off: the automatic one says it once, again only after it answered meanwhile; the button every time.</summary>
    [Fact]
    public async Task NasOff_IsShownOnceByTheAutomaticSync_UntilItAnswers()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        var on = false;
        var root = ReachabilityCache.RootOf(_fx.Group.NasRoot)!;
        var service = _fx.Service(exists: path => (on || !string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) && Directory.Exists(path));
        var warning = "Warning: " + Format(Strings.Log_NasUnavailable, root, 5);

        await _fx.SyncAsync(NasSyncTrigger.AfterOperation, service);
        Assert.Equal(new[] { warning }, _fx.TakeLog());
        await _fx.SyncAsync(NasSyncTrigger.Automatic, service);
        Assert.Empty(_fx.TakeLog());
        Assert.Equal(2, Count(LogFile, warning["Warning: ".Length..]));
        await _fx.SyncAsync(NasSyncTrigger.Manual, service);
        Assert.Equal(new[] { warning }, _fx.TakeLog());

        on = true;
        await _fx.SyncAsync(NasSyncTrigger.Automatic, service);
        Assert.Equal(Done(1, automatic: true), _fx.TakeLog()[^1]);

        on = false;
        await _fx.SyncAsync(NasSyncTrigger.Automatic, service);
        Assert.Equal(new[] { warning }, _fx.TakeLog());
    }

    /// <summary>Reads of the path take long: the limit of one read runs out (docs/rozbor_m4.md, 9).</summary>
    private sealed class SlowFreshReader(string path) : IFreshReader, IDisposable
    {
        private readonly FileSystemFreshReader _disk = new();
        private readonly ManualResetEventSlim _release = new();

        public FileFacts ReadFacts(string filePath)
        {
            if (string.Equals(filePath, path, StringComparison.OrdinalIgnoreCase))
                _release.Wait(TimeSpan.FromSeconds(30));
            return _disk.ReadFacts(filePath);
        }

        public FoundLock? FindLock(string filePath) => _disk.FindLock(filePath);

        public FileAttributes? ReadFolderAttributes(string folder) => _disk.ReadFolderAttributes(folder);

        public int? ReadInternetZone(string filePath) => _disk.ReadInternetZone(filePath);

        public void Dispose()
        {
            _release.Set();
            _release.Dispose();
        }
    }
}
