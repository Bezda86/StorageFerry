// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// The automatic synchronization to the NAS in the main window (docs/rozbor_m4.md, 3.4 and 9): some minutes after the
/// last save, after the start and after the settings, its turn among the other operations, and the tries after the NAS
/// did not answer. Nothing waits for a real time: the clock moves the test.
/// </summary>
public sealed class MainViewModelAutoSyncTests : NasWindowTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private bool _nasAnswers = true;

    private string Working => Pc("Working");

    /// <summary>The automatic synchronization is on, the first file is downloaded.</summary>
    private AppSettings SaveAutomatic(int downloaded = 1)
    {
        var settings = SaveGroup(downloaded, "Seznam.ods");
        settings.AutoSyncToNas = true;
        settings.AutoSyncDelayMinutes = 5;
        Store.SaveSettings(settings);
        return settings;
    }

    private static string NextAt(DateTimeOffset time) => Format(Strings.Main_NasStatus_Next, Local(time, "t"));

    private static string NothingWaits => Format(Strings.Main_NasStatus_AutoOn, 5, 1);

    /// <summary>The user saves the document in Working.</summary>
    private void SaveDocument(string content)
    {
        TempWorkspace.WriteFile(Path.Combine(Working, "Seznam.ods"), content, Clock.GetUtcNow().UtcDateTime);
        Watchers.Of(Working).Save("Seznam.ods");
    }

    private string OnNas() => File.ReadAllText(Nas("Working", "Seznam.ods"));

    /// <summary>The time passes and the automatic synchronization that came with it ends.</summary>
    private async Task PassAsync(MainViewModel vm, TimeSpan time)
    {
        Clock.Advance(time);
        await EndOf(vm.LastAutoSync);
    }

    /// <summary>A NAS that answers as the test says; the copies on it are in the temporary folder.</summary>
    private NasSyncService SwitchedNas() => NasService(path => _nasAnswers && Directory.Exists(path));

    // ------------------------------------------------------------------ After a save

    [Fact]
    public async Task SomeMinutesAfterTheLastSave_TheNasIsSynced()
    {
        SaveAutomatic();
        var vm = await CreateAndInitializeAsync();
        await vm.SyncNasCommand.ExecuteAsync();
        Assert.Equal(NothingWaits, vm.NasStatusText);
        var skip = vm.LogEntries.Count;

        SaveDocument("v2");
        Assert.Equal(NextAt(Now + Delay), vm.NasStatusText);
        Clock.Advance(TimeSpan.FromMinutes(3));
        SaveDocument("v3");
        Assert.Equal(NextAt(Now + TimeSpan.FromMinutes(8)), vm.NasStatusText);
        await PassAsync(vm, TimeSpan.FromMinutes(4));
        Assert.NotEqual("v3", OnNas());
        await PassAsync(vm, Minute);

        Assert.Equal("v3", OnNas());
        Assert.Equal(NothingWaits, vm.NasStatusText);
        Assert.Equal(Format(Strings.Main_NasLastSync, Local(Now + TimeSpan.FromMinutes(8))), vm.NasLastSyncText);
        Assert.Equal(new[] { Format(Strings.Log_NasCopied, "Seznam", "Working", Group.NasRoot), Format(Strings.Log_NasAutoSyncDone, Format(Strings.Log_Summary_Done, 1)) }, Log(vm, skip));
        Assert.False(vm.IsBusy);
    }

    /// <summary>
    /// An error nobody expected before the synchronization has its turn: the application goes on, log.txt has the type of the
    /// error and its call stack too (docs/bezpecnost.md, finding 10).
    /// </summary>
    [Fact]
    public async Task AnUnexpectedError_IsInTheLog()
    {
        SaveAutomatic();
        var vm = await CreateAndInitializeAsync(new NasSyncService { Clock = Clock, NewRound = _ => throw new InvalidOperationException("nečekaná chyba") });

        await PassAsync(vm, Delay);

        Assert.Equal(Format(Strings.Log_UnexpectedError, "nečekaná chyba"), vm.LogEntries[0].Message);
        AssertInLogFile("System.InvalidOperationException: nečekaná chyba", $" at {typeof(NasSyncService).FullName}.");
        Assert.False(vm.IsBusy);
    }

    /// <summary>What was saved while the application did not run comes after the start; with nothing to copy the log is silent.</summary>
    [Fact]
    public async Task SomeMinutesAfterTheStart_TheNasIsSynced()
    {
        SaveAutomatic();
        var vm = await CreateAndInitializeAsync();
        Assert.Equal(NextAt(Now + Delay), vm.NasStatusText);

        await PassAsync(vm, Delay);
        Assert.Equal(File.ReadAllText(Pc("Working", "Seznam.ods")), OnNas());

        var restarted = await CreateAndInitializeAsync();
        var skip = restarted.LogEntries.Count;
        await PassAsync(restarted, Delay);
        Assert.Empty(Log(restarted, skip));
        Assert.Equal(Format(Strings.Main_NasLastSync, Local(Now + Delay + Delay)), restarted.NasLastSyncText);
    }

    [Fact]
    public async Task ManagedFolders_AreWatchedToo()
    {
        var settings = SaveAutomatic();
        settings.Groups[0].ManagedFolders.Add(new ManagedFolder { Name = "Originals" });
        Store.SaveSettings(settings);
        Directory.CreateDirectory(Pc("Originals"));
        var vm = await CreateAndInitializeAsync();
        await vm.SyncNasCommand.ExecuteAsync();

        TempWorkspace.WriteFile(Pc("Originals", "Romány", "A1.jpg"), "obrázek", Saved);
        Watchers.Of(Pc("Originals")).Create(Path.Combine("Romány", "A1.jpg"));
        await PassAsync(vm, Delay);

        Assert.Equal("obrázek", File.ReadAllText(Nas("Originals", "Romány", "A1.jpg")));
    }

    // ------------------------------------------------------------------ The settings

    [Fact]
    public async Task SwitchedOnInTheSettings_ItStartsWithTheirDelay_SwitchedOffNothingWaits()
    {
        SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        Assert.Empty(Watchers.All);
        Assert.Equal(0, Clock.WaitingTimers);

        await ChangeSettingsAsync(vm, settings => (settings.AutoSyncToNas, settings.AutoSyncDelayMinutes) = (true, 60));
        Assert.Equal(NextAt(Now.AddMinutes(60)), vm.NasStatusText);
        await ChangeSettingsAsync(vm, settings => settings.AutoSyncDelayMinutes = 1);
        Assert.Equal(NextAt(Now + Minute), vm.NasStatusText);

        await ChangeSettingsAsync(vm, settings => settings.AutoSyncToNas = false);
        Assert.Equal(Format(Strings.Main_NasStatus_AutoOff, 1), vm.NasStatusText);
        Assert.Equal(0, Clock.WaitingTimers);
        Assert.All(Watchers.All, watcher => Assert.True(watcher.IsDisposed));
        await PassAsync(vm, TimeSpan.FromHours(2));
        Assert.False(Directory.Exists(Group.NasRoot));
    }

    /// <summary>The temporary mode ends a running timer, and nothing is watched in it (docs/rozbor_m4.md, 8).</summary>
    [Fact]
    public async Task TheTemporaryMode_EndsTheTimerAndTheWatching()
    {
        SaveAutomatic();
        var vm = await CreateAndInitializeAsync();
        SaveDocument("v2");

        await ChangeSettingsAsync(vm, settings => (settings.WorkingFoldersOnNas, settings.AutoSyncToNas) = (true, false));

        Assert.Equal(Strings.Main_NasStatus_WorkingOnNas, vm.NasStatusText);
        Assert.Equal(0, Clock.WaitingTimers);
        Assert.All(Watchers.All, watcher => Assert.True(watcher.IsDisposed));
        await PassAsync(vm, TimeSpan.FromHours(2));
        Assert.False(Directory.Exists(Group.NasRoot));
    }

    /// <summary>The mode and the automatic synchronization both on (settings.json edited by hand): still nothing.</summary>
    [Fact]
    public async Task InTheTemporaryMode_NothingIsWatched()
    {
        var settings = SaveAutomatic();
        settings.WorkingFoldersOnNas = true;
        Store.SaveSettings(settings);

        var vm = await CreateAndInitializeAsync();

        Assert.Empty(Watchers.All);
        Assert.Equal(0, Clock.WaitingTimers);
        await PassAsync(vm, TimeSpan.FromHours(2));
        Assert.False(Directory.Exists(Group.NasRoot));
    }

    private async Task ChangeSettingsAsync(MainViewModel vm, Action<AppSettings> change)
    {
        Dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            change(edited);
            return edited;
        };
        await vm.OpenSettingsCommand.ExecuteAsync();
    }

    // ------------------------------------------------------------------ Its turn among the other operations (3.5)

    /// <summary>The download writes into Working, which raises saves; the synchronization right after it covers them.</summary>
    [Fact]
    public async Task AfterADownload_ItsOwnWritesStartNoSecondSync()
    {
        SaveAutomatic();
        TempWorkspace.WriteFile(Server("Seznam.ods"), "nová verze z firmy", Saved.AddHours(1));
        var vm = await CreateAndInitializeAsync();
        var seen = new List<string>();
        OnServerPoint = (point, _) =>
        {
            if (point != OperationPoint.DownloadBaseline)
                return;
            Watchers.Of(Working).Rename("Seznam.ods.sf-3f9a1c2e.tmp", "Seznam.ods");
            seen.Add(vm.NasStatusText);
        };
        Clock.Advance(Minute);

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal(new[] { NextAt(Now + Minute + Delay) }, seen);
        Assert.Equal("nová verze z firmy", OnNas());
        Assert.Equal(NothingWaits, vm.NasStatusText);
        Assert.Equal(0, Clock.WaitingTimers);
    }

    /// <summary>The folder Working comes into being with the first download; from then on its saves are seen.</summary>
    [Fact]
    public async Task AfterTheFirstDownload_TheNewFolderIsWatched()
    {
        SaveAutomatic(downloaded: 0);
        var vm = await CreateAndInitializeAsync();
        Assert.Empty(Watchers.All);

        await vm.DownloadCommand.ExecuteAsync();
        SaveDocument("v2");

        Assert.Equal(NextAt(Now + Delay), vm.NasStatusText);
        await PassAsync(vm, Delay);
        Assert.Equal("v2", OnNas());
    }

    /// <summary>The document is saved while it is being copied: the timer goes on and the next synchronization has the save.</summary>
    [Fact]
    public async Task ASaveDuringTheSync_IsCopiedByTheNextOne()
    {
        SaveAutomatic();
        var vm = await CreateAndInitializeAsync();
        OnNasPoint = (point, _) =>
        {
            if (point != OperationPoint.NasState)
                return;
            OnNasPoint = null;
            SaveDocument("uloženo během synchronizace");
        };

        await vm.SyncNasCommand.ExecuteAsync();

        Assert.NotEqual("uloženo během synchronizace", OnNas());
        Assert.Equal(NextAt(Now + Delay), vm.NasStatusText);
        await PassAsync(vm, Delay);
        Assert.Equal("uloženo během synchronizace", OnNas());
        Assert.Equal(NothingWaits, vm.NasStatusText);
    }

    /// <summary>While the window of a download is open the synchronization waits for its turn – one, however many times it was due.</summary>
    [Fact]
    public async Task WhileAWindowIsOpen_OneSyncWaits()
    {
        SaveAutomatic();
        var vm = await CreateAndInitializeAsync();
        await vm.SyncNasCommand.ExecuteAsync();
        var syncs = CountSyncs(vm);
        var waiting = new List<Task>();
        var during = new List<string>();
        Dialogs.OnChooseDownload = _ =>
        {
            foreach (var version in new[] { "v2", "v3", "v4" })
            {
                SaveDocument(version);
                Clock.Advance(Delay);
                waiting.Add(vm.LastAutoSync);
            }
            during.Add(OnNas());
            return false;
        };
        TempWorkspace.WriteFile(Server("Seznam.ods"), "nová verze z firmy", Saved.AddHours(1));

        await vm.DownloadCommand.ExecuteAsync();
        await EndOf(Task.WhenAll(waiting));

        Assert.NotEqual("v4", Assert.Single(during));
        Assert.Equal("v4", OnNas());
        Assert.Single(syncs);
        Assert.Equal(NothingWaits, vm.NasStatusText);
    }

    /// <summary>
    /// The time comes while a long synchronization – also an automatic one – still runs: that one may have read the
    /// document before the save, so the request must not get lost.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DueDuringARunningSync_ItRunsAfterIt(bool automatic)
    {
        SaveAutomatic();
        var vm = await CreateAndInitializeAsync();
        var second = Task.CompletedTask;
        OnNasPoint = (point, _) =>
        {
            if (point != OperationPoint.NasState)
                return;
            OnNasPoint = null;
            SaveDocument("uloženo během synchronizace");
            Clock.Advance(Delay);
            second = vm.LastAutoSync;
        };

        if (automatic)
            await PassAsync(vm, Delay);
        else
            await vm.SyncNasCommand.ExecuteAsync();
        await EndOf(second);

        Assert.Equal("uloženo během synchronizace", OnNas());
        Assert.Equal(NothingWaits, vm.NasStatusText);
    }

    /// <summary>Switched off in Settings while it waited for its turn: it ends without a word.</summary>
    [Fact]
    public async Task SwitchedOffWhileItWaits_ItDoesNotRun()
    {
        SaveAutomatic();
        using var checking = new ManualResetEventSlim(initialState: true);
        var vm = await CreateAndInitializeAsync(server: ServerService(path => checking.Wait(TimeSpan.FromSeconds(20)) && Directory.Exists(path)));
        var check = Task.CompletedTask;
        Dialogs.OnEditSettings = (current, _) =>
        {
            // A check is running when the settings are saved, so they wait for it.
            checking.Reset();
            check = vm.CheckServerCommand.ExecuteAsync();
            var edited = current.Clone();
            edited.AutoSyncToNas = false;
            return edited;
        };

        var settings = vm.OpenSettingsCommand.ExecuteAsync();
        Clock.Advance(Delay);
        var waiting = vm.LastAutoSync;
        Assert.False(waiting.IsCompleted);
        checking.Set();
        await EndOf(Task.WhenAll(check, settings, waiting));

        Assert.False(vm.Settings.AutoSyncToNas);
        Assert.False(Directory.Exists(Group.NasRoot));
        Assert.Equal(0, Clock.WaitingTimers);
    }

    private static List<string> CountSyncs(MainViewModel vm)
    {
        var syncs = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.BusyText) && vm.BusyText == Format(Strings.Main_Busy_ComparingNas, 0, 1))
                syncs.Add(vm.BusyText);
        };
        return syncs;
    }

    // ------------------------------------------------------------------ The NAS does not answer (9)

    /// <summary>
    /// The disks of the NAS may only be starting, so the first time is silent; then one warning, a try after every delay
    /// of the settings, and when the NAS is back, everything is copied.
    /// </summary>
    [Fact]
    public async Task NasOff_IsTriedAgainInAMinute_ThenAfterTheDelay_UntilItAnswers()
    {
        SaveAutomatic();
        _nasAnswers = false;
        var vm = await CreateAndInitializeAsync(SwitchedNas());
        var skip = vm.LogEntries.Count;
        var syncs = CountSyncs(vm);

        await PassAsync(vm, Delay);
        Assert.Empty(Log(vm, skip));
        Assert.Empty(syncs);
        Assert.Equal(Strings.Main_NasLastSync_Never, vm.NasLastSyncText);
        Assert.Equal(NextAt(Now + Delay + Minute), vm.NasStatusText);

        await PassAsync(vm, Minute);
        var root = Path.GetPathRoot(Group.NasRoot);
        Assert.Equal(new[] { Format(Strings.Log_NasUnavailable, root, 5) }, Log(vm, skip));
        Assert.Equal(Format(Strings.Main_NasLastSync_NeverUnavailable, Local(Now + Delay + Minute)), vm.NasLastSyncText);
        Assert.True(vm.NasNeedsAttention);
        Assert.Equal(Now.AddMinutes(6).UtcDateTime, Store.LoadState(out _).Nas.UnavailableSinceUtc);
        Assert.Equal(NextAt(Now + Delay + Minute + Delay), vm.NasStatusText);

        await PassAsync(vm, Delay);
        await PassAsync(vm, Delay);
        Assert.Single(Log(vm, skip));
        Assert.Equal(Format(Strings.Main_NasLastSync_NeverUnavailable, Local(Now + Delay + Minute)), vm.NasLastSyncText);

        _nasAnswers = true;
        await PassAsync(vm, Delay);
        Assert.Equal(File.ReadAllText(Pc("Working", "Seznam.ods")), OnNas());
        Assert.Equal(Format(Strings.Main_NasLastSync, Local(Now.AddMinutes(21))), vm.NasLastSyncText);
        Assert.False(vm.NasNeedsAttention);
        Assert.Equal(NothingWaits, vm.NasStatusText);

        // The next time it does not answer, it is reported again – and silent for the first minute again.
        _nasAnswers = false;
        skip = vm.LogEntries.Count;
        SaveDocument("v2");
        await PassAsync(vm, Delay);
        Assert.Empty(Log(vm, skip));
        await PassAsync(vm, Minute);
        Assert.Equal(new[] { Format(Strings.Log_NasUnavailable, root, 5) }, Log(vm, skip));
    }

    /// <summary>The same after Sync now and after a download, when the automatic synchronization is on (answer 2 in 19.2).</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task AnySyncWithoutAnAnswer_IsTriedAgain_OnlyWithTheAutomaticOne(bool afterDownload, bool automatic)
    {
        var settings = SaveAutomatic(downloaded: 0);
        settings.AutoSyncToNas = automatic;
        Store.SaveSettings(settings);
        _nasAnswers = false;
        var vm = await CreateAndInitializeAsync(SwitchedNas());

        await (afterDownload ? vm.DownloadCommand : vm.SyncNasCommand).ExecuteAsync();

        Assert.Equal(Format(Strings.Log_NasUnavailable, Path.GetPathRoot(Group.NasRoot), 5), vm.LogEntries[0].Message);
        Assert.Equal(automatic ? NextAt(Now + Minute) : Format(Strings.Main_NasStatus_AutoOff, 1), vm.NasStatusText);
        if (!automatic)
        {
            Assert.Equal(0, Clock.WaitingTimers);
            return;
        }

        // Without a new answer the second try is after the delay of the settings; the window has the warning already.
        var skip = vm.LogEntries.Count;
        await PassAsync(vm, Minute);
        Assert.Empty(Log(vm, skip));
        Assert.Equal(NextAt(Now + Minute + Delay), vm.NasStatusText);

        // And pressing the button again starts anew with a minute.
        await vm.SyncNasCommand.ExecuteAsync();
        Assert.Equal(NextAt(Now + Minute + Minute), vm.NasStatusText);
    }

    /// <summary>The NAS was asked just before it woke up and Sync now was faster: no warning about a NAS that works.</summary>
    [Fact]
    public async Task AnAnswerOlderThanAnotherSync_IsNotReported()
    {
        SaveAutomatic();
        using var asked = new ManualResetEventSlim();
        using var answer = new ManualResetEventSlim();
        var late = false;
        _nasAnswers = false;
        var vm = await CreateAndInitializeAsync(NasService(path =>
        {
            if (!late)
                return _nasAnswers && Directory.Exists(path);
            late = false;
            asked.Set();
            answer.Wait(TimeSpan.FromSeconds(4));
            return false;
        }));
        await PassAsync(vm, Delay);
        late = true;
        Clock.Advance(Minute);
        Assert.True(IsSet(asked));
        _nasAnswers = true;

        await vm.SyncNasCommand.ExecuteAsync();
        answer.Set();
        await EndOf(vm.LastAutoSync);

        Assert.Equal(Format(Strings.Main_NasLastSync, Local(Now + Delay + Minute)), vm.NasLastSyncText);
        Assert.False(vm.NasNeedsAttention);
        Assert.DoesNotContain(Format(Strings.Log_NasUnavailable, Path.GetPathRoot(Group.NasRoot), 5), Log(vm));
        Assert.Equal(NextAt(Now + Delay + Minute + Minute), vm.NasStatusText);
    }

    // ------------------------------------------------------------------ Folders that cannot be watched

    [Fact]
    public async Task AFolderThatCannotBeWatched_IsInTheLogOnce()
    {
        SaveAutomatic();
        Watchers.Refused.Add(Working);
        var expected = Format(Strings.Log_NasWatchFailed, Working, FakeFolderWatchers.RefusedReason);

        var vm = await CreateAndInitializeAsync();
        await vm.SyncNasCommand.ExecuteAsync();
        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Single(vm.LogEntries, entry => entry.Message == expected && entry.Level == LogLevel.Warning);
        Assert.Equal(File.ReadAllText(Pc("Working", "Seznam.ods")), OnNas());
    }

    /// <summary>The window was closed while the NAS was asked: nothing more happens, also no error.</summary>
    [Fact]
    public async Task ClosedWhileItWaits_NothingHappens()
    {
        SaveAutomatic();
        using var asked = new ManualResetEventSlim();
        using var answer = new ManualResetEventSlim();
        var vm = await CreateAndInitializeAsync(NasService(path =>
        {
            asked.Set();
            return answer.Wait(TimeSpan.FromSeconds(4)) && Directory.Exists(path);
        }));
        var lines = vm.LogEntries.Count;
        Clock.Advance(Delay);
        Assert.True(IsSet(asked));

        vm.Dispose();
        answer.Set();
        await EndOf(vm.LastAutoSync);

        Assert.False(Directory.Exists(Group.NasRoot));
        Assert.Equal(lines, vm.LogEntries.Count);
        Assert.Equal(0, Clock.WaitingTimers);
    }
}
