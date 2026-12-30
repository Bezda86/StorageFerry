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
/// The block PC and NAS of the main window (docs/rozbor_m4.md, 3.2, 3.3, 8 and 10): Sync now, the synchronization after a
/// download and an upload, the texts of the block and the temporary mode. Data only in a temporary folder (CLAUDE.md,
/// rule 8); the synchronization itself has its own tests.
/// </summary>
public sealed class MainViewModelNasTests : NasWindowTests
{
    // ------------------------------------------------------------------ Sync now (3.2)

    [Fact]
    public async Task SyncNow_CopiesToTheNas_AndTheBlockSaysWhen()
    {
        SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        Assert.True(vm.SyncNasCommand.CanExecute(null));
        Assert.Equal(Format(Strings.Main_SyncNas_ToolTip, "Current", "Working"), vm.SyncNasToolTip);
        Assert.Equal(Strings.Main_NasLastSync_Never, vm.NasLastSyncText);
        var before = vm.LogEntries.Count;

        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Equal(File.ReadAllText(Pc("Working", "Seznam.ods")), File.ReadAllText(Nas("Working", "Seznam.ods")));
        Assert.Equal(File.ReadAllText(Pc("Current", "Seznam.ods")), File.ReadAllText(Nas("Current", "Seznam.ods")));
        Assert.Equal(Format(Strings.Main_NasLastSync, Local(Now)), vm.NasLastSyncText);
        Assert.False(vm.NasNeedsAttention);
        Assert.False(vm.IsBusy);
        Assert.Equal(new[] { Format(Strings.Log_NasCopied, "Seznam", "Working, Current", Group.NasRoot), Format(Strings.Log_NasSyncDone, Format(Strings.Log_Summary_Done, 1)) }, Log(vm, before).TakeLast(2));
        Assert.Equal(Now.UtcDateTime, Store.LoadState(out _).Nas.LastSyncUtc);

        before = vm.LogEntries.Count;
        await vm.SyncNasCommand.ExecuteAsync();
        Assert.Equal(new[] { Strings.Log_NasUpToDate }, Log(vm, before));
    }

    [Fact]
    public async Task SyncNow_WithoutAGroupOnNas_IsInactiveAndSaysWhy()
    {
        Group = Ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods");
        Store.SaveSettings(TempWorkspace.CreateSettings(Group));

        var vm = await CreateAndInitializeAsync();

        Assert.True(vm.ShowsSyncButton);
        Assert.False(vm.SyncNasCommand.CanExecute(null));
        Assert.Equal(Strings.Main_NasStatus_NoGroups, vm.SyncNasToolTip);
    }

    /// <summary>After a root folder on the NAS was added in Settings, the button works without a restart.</summary>
    [Fact]
    public async Task SyncNow_IsActiveAfterTheNasWasAddedInSettings()
    {
        Group = Ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods");
        Store.SaveSettings(TempWorkspace.CreateSettings(Group));
        var vm = await CreateAndInitializeAsync();
        var refreshed = 0;
        vm.SyncNasCommand.CanExecuteChanged += (_, _) => refreshed++;
        Dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.Groups[0].NasRoot = Path.Combine(Ws.Nas, "UKÁZKA 1");
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.True(vm.SyncNasCommand.CanExecute(null));
        Assert.True(refreshed > 0);
        Assert.Equal(Format(Strings.Main_SyncNas_ToolTip, "Current", "Working"), vm.SyncNasToolTip);
    }

    /// <summary>Only one operation at a time (rule 7): the buttons are inactive while the synchronization runs.</summary>
    [Fact]
    public async Task DuringTheSync_TheOtherButtonsAreInactive()
    {
        SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        var active = new List<bool>();
        OnNasPoint = (point, _) =>
        {
            if (point == OperationPoint.NasRename)
                active.AddRange([vm.IsBusy, vm.SyncNasCommand.CanExecute(null), vm.DownloadCommand.CanExecute(null), vm.UploadCommand.CanExecute(null), vm.CheckServerCommand.CanExecute(null), vm.OpenSettingsCommand.CanExecute(null)]);
        };

        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Equal(new[] { true, false, false, false, false, false }, active.Take(6));
        Assert.True(vm.SyncNasCommand.CanExecute(null));
    }

    [Fact]
    public async Task Progress_ShowsTheComparisonTheCopiesAndTheFolder()
    {
        var settings = SaveGroup(1, "Seznam.ods", "Stav.ods");
        settings.Groups[0].ManagedFolders.Add(new ManagedFolder { Name = "Originals" });
        Store.SaveSettings(settings);
        TempWorkspace.WriteFile(Pc("Originals", "A1.jpg"), "A1", Saved);
        TempWorkspace.WriteFile(Pc("Originals", "A2.jpg"), "A2", Saved);
        var vm = await CreateAndInitializeAsync();
        var texts = new List<(string, int, int)>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.BusyText) && vm.BusyText.Length > 0)
                texts.Add((vm.BusyText, vm.ProgressValue, vm.ProgressMaximum));
        };

        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Equal(
            new[]
            {
                (Format(Strings.Main_Busy_ComparingNas, 0, 3), 0, 0),
                (Format(Strings.Main_Busy_ComparingNas, 1, 3), 1, 3),
                (Format(Strings.Main_Busy_ComparingNas, 2, 3), 2, 3),
                (Format(Strings.Main_Busy_ComparingNas, 3, 3), 3, 3),
                (Format(Strings.Main_Busy_SyncingNas, 1, 2), 1, 2),
                (Format(Strings.Main_Busy_SyncingNas, 2, 2), 2, 2),
                (Format(Strings.Main_SyncingNasFolder, "Originals", 1, 2), 1, 2),
                (Format(Strings.Main_SyncingNasFolder, "Originals", 2, 2), 2, 2),
            },
            texts);
        Assert.Equal(0, vm.ProgressMaximum);
    }

    /// <summary>Temporary files of an interrupted synchronization: one line per run, and they stay.</summary>
    [Fact]
    public async Task LeftoverTemporaryFilesOnNas_AreLoggedOncePerRun()
    {
        SaveGroup(1, "Seznam.ods");
        var leftover = Nas("Working", TempFiles.NameFor("Seznam.ods"));
        TempWorkspace.WriteFile(leftover, "přerušeno", Now.UtcDateTime.AddDays(-2));
        var vm = await CreateAndInitializeAsync();

        await vm.SyncNasCommand.ExecuteAsync();
        await vm.SyncNasCommand.ExecuteAsync();

        var expected = Format(Strings.Log_TempLeftover, Nas("Working"), Path.GetFileName(leftover), Strings.App_Name);
        Assert.Single(vm.LogEntries, entry => entry.Message == expected && entry.Level == LogLevel.Warning);
        Assert.True(File.Exists(leftover));
    }

    // ------------------------------------------------------------------ The texts of the block (10)

    [Fact]
    public async Task TheBlock_CountsFilesAndManagedFolders()
    {
        var settings = SaveGroup(0, "Seznam.ods", "Stav.ods", "Neaktivní.ods");
        Group.Files[2].IsActive = false;
        Group.ManagedFolders.Add(new ManagedFolder { Name = "Originals" });
        var office = Ws.CreateGroup("Kancelář", false, "Nabídky.ods");
        office.ManagedFolders.Add(new ManagedFolder { Name = "Faktury" });
        settings.Groups.Add(office);
        Store.SaveSettings(settings);
        Assert.Equal(Format(Strings.Main_NasStatus_AutoOff_Folders, 2, 1), (await CreateAndInitializeAsync()).NasStatusText);

        // With the automatic synchronization the counts are shown when nothing waits: after the start something does.
        settings.AutoSyncToNas = true;
        settings.AutoSyncDelayMinutes = 7;
        Store.SaveSettings(settings);
        var vm = await CreateAndInitializeAsync();
        Assert.Equal(Format(Strings.Main_NasStatus_Next, Local(Now.AddMinutes(7), "t")), vm.NasStatusText);
        await vm.SyncNasCommand.ExecuteAsync();
        Assert.Equal(Format(Strings.Main_NasStatus_AutoOn_Folders, 7, 2, 1), vm.NasStatusText);
    }

    /// <summary>A copy open on the NAS: the second line says how many files are missing, until they are copied.</summary>
    [Fact]
    public async Task NotCopied_IsInTheBlockUntilItIsCopied()
    {
        SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        await vm.SyncNasCommand.ExecuteAsync();
        TempWorkspace.WriteFile(Pc("Working", "Seznam.ods"), "nová verze", DateTime.UtcNow);
        var lockFile = TempWorkspace.CreateLibreOfficeLock(Nas("Working", "Seznam.ods"), "Karel", "NOTEBOOK");

        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Equal(Format(Strings.Main_NasLastSync_NotCopied, Local(Now), 1), vm.NasLastSyncText);
        Assert.True(vm.NasNeedsAttention);

        // Also after a restart: the block comes from state.json.
        var restarted = await CreateAndInitializeAsync();
        Assert.Equal(Format(Strings.Main_NasLastSync_NotCopied, Local(Now), 1), restarted.NasLastSyncText);
        Assert.True(restarted.NasNeedsAttention);

        File.Delete(lockFile);
        await vm.SyncNasCommand.ExecuteAsync();
        Assert.Equal(Format(Strings.Main_NasLastSync, Local(Now)), vm.NasLastSyncText);
        Assert.False(vm.NasNeedsAttention);
    }

    /// <summary>The NAS is off: one warning, the last synchronization stays in the block with the time of the failure.</summary>
    [Fact]
    public async Task NasOff_IsInTheLogAndInTheBlock()
    {
        var settings = SaveGroup(1, "Seznam.ods");
        settings.Groups[0].NasRoot = NasOff + @"\UKÁZKA 1";
        Store.SaveSettings(settings);
        var vm = await CreateAndInitializeAsync(NasService(ExistsExceptNas));
        var before = vm.LogEntries.Count;

        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Equal(new[] { Format(Strings.Log_NasUnavailable, NasOff, 5) }, Log(vm, before));
        Assert.Equal(Format(Strings.Main_NasLastSync_NeverUnavailable, Local(Now)), vm.NasLastSyncText);
        Assert.True(vm.NasNeedsAttention);
        Assert.Empty(Dialogs.Errors);
        Assert.Empty(Dialogs.Infos);
    }

    /// <summary>Since when the NAS does not answer: only the time on the day of the last synchronization, otherwise with the date.</summary>
    [Theory]
    [InlineData(6, "t")]
    [InlineData(60 * 24, "g")]
    public async Task NasUnavailable_ShowsTheLastSyncAndSinceWhen(int minutesLater, string format)
    {
        SaveGroup(0, "Seznam.ods");
        var state = Store.LoadState(out _);
        state.Nas.LastSyncUtc = Now.UtcDateTime;
        state.Nas.NotCopied = 3;
        state.Nas.UnavailableSinceUtc = Now.AddMinutes(minutesLater).UtcDateTime;
        Store.SaveState(state);

        var vm = await CreateAndInitializeAsync();

        Assert.Equal(Format(Strings.Main_NasLastSync_Unavailable, Local(Now), Local(Now.AddMinutes(minutesLater), format)), vm.NasLastSyncText);
        Assert.True(vm.NasNeedsAttention);
    }

    /// <summary>The root folders on the NAS were removed in Settings: what was missing there concerns nobody any more.</summary>
    [Fact]
    public async Task WithoutAGroupOnNas_NothingIsOrange()
    {
        var settings = SaveGroup(0, "Seznam.ods");
        settings.Groups[0].NasRoot = string.Empty;
        Store.SaveSettings(settings);
        var state = Store.LoadState(out _);
        state.Nas.LastSyncUtc = Now.UtcDateTime;
        state.Nas.NotCopied = 3;
        state.Nas.UnavailableSinceUtc = Now.UtcDateTime;
        Store.SaveState(state);

        var vm = await CreateAndInitializeAsync();

        Assert.Equal(Strings.Main_NasStatus_NoGroups, vm.NasStatusText);
        Assert.Equal(Format(Strings.Main_NasLastSync, Local(Now)), vm.NasLastSyncText);
        Assert.False(vm.NasNeedsAttention);
    }

    // ------------------------------------------------------------------ After a download and an upload (3.3)

    /// <summary>Also with the automatic synchronization off: right after the download its result is on the NAS.</summary>
    [Fact]
    public async Task AfterADownload_TheNasIsSynced()
    {
        SaveGroup(0, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        var before = vm.LogEntries.Count;

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal(File.ReadAllText(Server("Seznam.ods")), File.ReadAllText(Nas("Working", "Seznam.ods")));
        Assert.Equal(File.ReadAllText(Server("Seznam.ods")), File.ReadAllText(Nas("Current", "Seznam.ods")));
        var log = Log(vm, before);
        var downloaded = log.IndexOf(Format(Strings.Log_DownloadDone, Format(Strings.Log_Summary_Done, 1)));
        var synced = log.IndexOf(Format(Strings.Log_NasCopied, "Seznam", "Working, Current, " + Format(Strings.Log_NasPart_Backups, 1), Group.NasRoot));
        Assert.True(downloaded >= 0 && synced > downloaded, string.Join(Environment.NewLine, log));
        Assert.Equal(Format(Strings.Main_NasLastSync, Local(Now)), vm.NasLastSyncText);
        Assert.Equal(Strings.Status_Ok, vm.Files[0].StatusText);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task AfterAnUpload_TheNasHasTheNewVersionAndTheBackup()
    {
        SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        await vm.SyncNasCommand.ExecuteAsync();
        TempWorkspace.WriteFile(Pc("Working", "Seznam.ods"), "v2", Saved.AddDays(1));

        await vm.UploadCommand.ExecuteAsync();

        Assert.Equal("v2", File.ReadAllText(Server("Seznam.ods")));
        Assert.Equal("v2", File.ReadAllText(Nas("Working", "Seznam.ods")));
        Assert.Equal("v2", File.ReadAllText(Nas("Current", "Seznam.ods")));
        Assert.Equal(
            Directory.GetFiles(Pc("Backup")).Select(Path.GetFileName).Order(),
            Directory.Exists(Nas("Backup")) ? Directory.GetFiles(Nas("Backup")).Select(Path.GetFileName).Order() : []);
    }

    /// <summary>The window was closed, or there was nothing to upload: the NAS is not touched.</summary>
    [Fact]
    public async Task WithoutADownloadOrAnUpload_TheNasIsNotSynced()
    {
        SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        Dialogs.OnChooseDownload = _ => false;
        Dialogs.OnConfirmUpload = _ => false;

        await vm.UploadCommand.ExecuteAsync();
        TempWorkspace.WriteFile(Pc("Working", "Seznam.ods"), "v2", DateTime.UtcNow);
        await vm.DownloadCommand.ExecuteAsync();
        await vm.UploadCommand.ExecuteAsync();
        await vm.CheckServerCommand.ExecuteAsync();

        Assert.False(Directory.Exists(Group.NasRoot));
        Assert.Equal(Strings.Main_NasLastSync_Never, vm.NasLastSyncText);
    }

    /// <summary>The download did not start (the working folders turned out to be on a server): the NAS is not synced either.</summary>
    [Fact]
    public async Task ADownloadThatDidNotStart_DoesNotSyncTheNas()
    {
        SaveGroup(0, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        Dialogs.OnChooseDownload = window =>
        {
            Drives.Network(Ws.Root[..1], @"\\NAS\Data");
            window.ConfirmCommand.Execute(null);
            return true;
        };

        await vm.DownloadCommand.ExecuteAsync();

        Assert.False(Directory.Exists(Group.NasRoot));
        Assert.Equal(Strings.Main_NasLastSync_Never, vm.NasLastSyncText);
    }

    /// <summary>The NAS is off: the download is done, its result is in the log before the warning about the NAS.</summary>
    [Fact]
    public async Task NasOff_TheDownloadIsStillDone()
    {
        var settings = SaveGroup(0, "Seznam.ods");
        settings.Groups[0].NasRoot = NasOff + @"\UKÁZKA 1";
        Store.SaveSettings(settings);
        var vm = await CreateAndInitializeAsync(NasService(ExistsExceptNas));
        var before = vm.LogEntries.Count;

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal(File.ReadAllText(Server("Seznam.ods")), File.ReadAllText(Pc("Working", "Seznam.ods")));
        var log = Log(vm, before);
        Assert.Contains(Format(Strings.Log_DownloadDone, Format(Strings.Log_Summary_Done, 1)), log);
        Assert.Equal(Format(Strings.Log_NasUnavailable, NasOff, 5), log[^1]);
    }

    // ------------------------------------------------------------------ The temporary mode (8)

    /// <summary>
    /// In the temporary mode none of the ways starts a synchronization: no read of the NAS as a mirror, no line, no state. A
    /// root folder on the NAS can stay only in a settings.json edited by hand, which starts no download either
    /// (docs/bezpecnost.md, finding 9).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InTheTemporaryMode_NothingIsSynced(bool rootOnNasLeft)
    {
        var settings = SaveGroup(0, "Seznam.ods");
        var rootOnNas = Group.NasRoot;
        settings.WorkingFoldersOnNas = true;
        if (!rootOnNasLeft)
            Group.NasRoot = string.Empty;
        Store.SaveSettings(settings);
        var touched = 0;
        OnNasPoint = (_, _) => touched++;
        var vm = await CreateAndInitializeAsync(NasService(exists: _ => { touched++; return true; }));

        Assert.False(vm.ShowsSyncButton);
        Assert.False(vm.SyncNasCommand.CanExecute(null));
        await vm.SyncNasCommand.ExecuteAsync();
        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal(!rootOnNasLeft, File.Exists(Pc("Working", "Seznam.ods")));
        Assert.Equal(0, touched);
        Assert.False(Directory.Exists(rootOnNas));
        Assert.Equal(Strings.Main_NasStatus_SyncNotUsed, vm.NasLastSyncText);
        Assert.Null(Store.LoadState(out _).Nas.LastSyncUtc);
        Assert.DoesNotContain(Log(vm), line => line.StartsWith(Strings.Log_NasSyncDone[..8], StringComparison.Ordinal));
    }

    /// <summary>
    /// An error nobody expected ends only the synchronization, not the application; log.txt has its type and call stack too
    /// (docs/bezpecnost.md, finding 10).
    /// </summary>
    [Fact]
    public async Task AnUnexpectedError_IsInTheLog()
    {
        SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        OnNasPoint = (point, _) =>
        {
            if (point == OperationPoint.NasRootCheck)
                throw new InvalidOperationException("nečekaná chyba");
        };

        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Equal(Format(Strings.Log_UnexpectedError, "nečekaná chyba"), vm.LogEntries[0].Message);
        AssertInLogFile("System.InvalidOperationException: nečekaná chyba", $" at {typeof(NasSyncService).FullName}.");
        Assert.False(Directory.Exists(Group.NasRoot));
        Assert.False(vm.IsBusy);
        Assert.True(vm.SyncNasCommand.CanExecute(null));
    }
}
