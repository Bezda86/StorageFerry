// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>Main window (reference: MainViewModelTests, the parts of M1 and M1b); data only in a temporary folder.</summary>
public sealed class MainViewModelTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeShell _shell = new();
    private readonly List<MainViewModel> _created = [];

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        _ws.Dispose();
    }

    private AppDataStore Store => new(_ws.AppData);

    [Fact]
    public void Title_WithoutADataFolder_IsTheNameOfTheApplication() => Assert.Equal("StorageFerry", Create().Title);

    /// <summary>The trial with --data shows its folder, so nobody takes it for the application with the real files.</summary>
    [Fact]
    public void Title_WithADataFolder_ShowsItToo() =>
        Assert.Equal(@"StorageFerry – C:\Test\M4c-nas\data", Create(dataFolder: @"C:\Test\M4c-nas\data").Title);

    [Fact]
    public void VersionTextShowsVersionAndCommit()
    {
        var viewModel = Create(new AppVersion("0.1.0", "1a2b3c4"));

        Assert.Equal(
            string.Format(CultureInfo.CurrentCulture, Strings.App_VersionWithCommit, "0.1.0", "1a2b3c4"),
            viewModel.VersionText);
    }

    [Fact]
    public void VersionTextWithoutCommitShowsOnlyVersion()
    {
        var viewModel = Create(new AppVersion("0.0.0", null));

        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.App_Version, "0.0.0"), viewModel.VersionText);
    }

    /// <summary>The milestones of docs/plan.md in which the functions of the buttons come.</summary>
    [Theory]
    [InlineData(nameof(MainViewModel.BackupToolTip), "M6")]
    public void ToolTipOfInactiveButtonNamesItsMilestone(string property, string milestone)
    {
        var viewModel = Create(new AppVersion("0.0.1", null));

        var toolTip = typeof(MainViewModel).GetProperty(property)?.GetValue(viewModel);

        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.Main_AvailableFromMilestone, milestone), toolTip);
    }

    [Fact]
    public async Task Initialize_ShowsActiveFilesByGroupsWithTheirGroup()
    {
        var sklep = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods", "Starý.ods", "Evidence klíčů.xlsx");
        sklep.Files[1].IsActive = false;
        var office = _ws.CreateGroup("Kancelář", false, "Nabídky.ods");
        Store.SaveSettings(TempWorkspace.CreateSettings(sklep, office));

        var vm = await CreateAndInitializeAsync();

        Assert.Equal(new[] { "Seznam", "Evidence klíčů", "Nabídky" }, vm.Files.Select(f => f.Name));
        Assert.Equal(new[] { "UKÁZKA 1", "UKÁZKA 1", "Kancelář" }, vm.Files.Select(f => f.GroupName));
        Assert.False(vm.HasNoFiles);
        Assert.False(vm.IsBusy);
        // The check after the start found no baseline (reference: Initialize_ShowsFilesAsNotDownloaded).
        Assert.All(vm.Files, row => Assert.Equal(Strings.Status_NotDownloaded, row.StatusText));
        Assert.Equal(TextFormat.Format(Strings.Log_FilesLoaded, 3), vm.LogEntries[0].Message);
    }

    [Fact]
    public async Task Initialize_TooltipShowsAllFoldersOfTheFile()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods");
        Store.SaveSettings(TempWorkspace.CreateSettings(group));

        var vm = await CreateAndInitializeAsync();

        var row = Assert.Single(vm.Files);
        Assert.Equal(TextFormat.Format(Strings.Main_FileFolders_Header, "Seznam.ods", "UKÁZKA 1"), row.FoldersHeader);
        Assert.Equal(
            new[]
            {
                (Strings.Folder_Place_Server, Strings.Folder_ServerMain, group.ServerRoot),
                ("", Strings.Folder_ServerBackup, Path.Combine(group.ServerRoot, "Backup")),
                (Strings.Folder_Place_Pc, Strings.Folder_Current, Path.Combine(group.PcRoot, "Current")),
                ("", Strings.Folder_Working, Path.Combine(group.PcRoot, "Working")),
                ("", Strings.Folder_Backup, Path.Combine(group.PcRoot, "Backup")),
                ("", Strings.Folder_Archive, Path.Combine(group.PcRoot, "Archive")),
                (Strings.Folder_Place_Nas, Strings.Folder_Current, Path.Combine(group.NasRoot, "Current")),
                ("", Strings.Folder_Working, Path.Combine(group.NasRoot, "Working")),
                ("", Strings.Folder_Backup, Path.Combine(group.NasRoot, "Backup")),
                ("", Strings.Folder_Archive, Path.Combine(group.NasRoot, "Archive")),
            },
            row.Folders.Select(line => (line.PlaceText, line.FolderText, line.Path)));
        Assert.True(row.HasNas);
        Assert.False(row.ShowsNasNotSet);
    }

    [Fact]
    public async Task Initialize_TooltipOfGroupWithoutNasSaysSo()
    {
        Store.SaveSettings(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods")));

        var vm = await CreateAndInitializeAsync();

        var row = Assert.Single(vm.Files);
        Assert.Equal(6, row.Folders.Count);
        Assert.DoesNotContain(row.Folders, line => line.PlaceText == Strings.Folder_Place_Nas);
        Assert.True(row.ShowsNasNotSet);
        Assert.Equal(Strings.Main_FileFolders_NasNotSet, row.NasNotSetText);
    }

    [Fact]
    public async Task Initialize_UsesSavedFolderNames()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods");
        var settings = TempWorkspace.CreateSettings(group);
        settings.FolderNames = FolderNames.Defaults(AppLanguage.Czech);
        Store.SaveSettings(settings);

        var vm = await CreateAndInitializeAsync();

        Assert.Contains(vm.Files[0].Folders, line => line.Path == Path.Combine(group.PcRoot, "Pracovní"));
    }

    [Fact]
    public async Task Initialize_WithoutSettings_ShowsHint()
    {
        var vm = await CreateAndInitializeAsync();

        Assert.True(vm.HasNoFiles);
        Assert.Empty(vm.Files);
        Assert.Equal(Strings.Log_NoFiles, vm.LogEntries[0].Message);
        Assert.Equal(TextFormat.Format(Strings.Log_AppStarted, vm.VersionText), vm.LogEntries[^1].Message);
        Assert.Empty(_dialogs.Errors);
    }

    [Fact]
    public async Task Initialize_DataOfVersion1_AreSetAsideWithWarningsAndNoDialog()
    {
        File.WriteAllText(Store.SettingsPath, """{ "SchemaVersion": 1, "Language": "cs", "Files": [ { "DisplayName": "Seznam", "ServerPath": "\\\\server\\Seznam.ods" } ] }""");
        File.WriteAllText(Store.StatePath, """{ "SchemaVersion": 1, "Files": {} }""");

        var vm = await CreateAndInitializeAsync();

        Assert.Empty(_dialogs.Errors);
        Assert.True(vm.HasNoFiles);
        var settingsAside = Assert.Single(Directory.GetFiles(_ws.AppData, "settings.json.v1-*"));
        var stateAside = Assert.Single(Directory.GetFiles(_ws.AppData, "state.json.v1-*"));
        var warnings = vm.LogEntries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).Reverse().ToList();
        Assert.Equal(
            new[]
            {
                TextFormat.Format(Strings.AppData_Version1SetAside, AppDataStore.SettingsFileName, settingsAside),
                TextFormat.Format(Strings.AppData_Version1SetAside, AppDataStore.StateFileName, stateAside),
            },
            warnings);
        Assert.Equal(Strings.Log_NoFiles, vm.LogEntries[0].Message);
        Assert.Equal("cs", vm.Settings.Language);
        Assert.False(File.Exists(Store.SettingsPath));
    }

    [Fact]
    public async Task Initialize_CorruptedSettings_ShowsErrorAndLogsIt()
    {
        File.WriteAllText(Store.SettingsPath, "{ tohle není JSON");

        var vm = await CreateAndInitializeAsync();

        var error = Assert.Single(_dialogs.Errors);
        Assert.Contains(vm.LogEntries, e => e.Level == LogLevel.Error && e.Message == error);
        Assert.True(vm.HasNoFiles);
        Assert.Single(Directory.GetFiles(_ws.AppData, "settings.json.corrupt-*"));
    }

    [Fact]
    public async Task Initialize_CorruptedState_OnlyLogsWarning()
    {
        File.WriteAllText(Store.StatePath, "{");

        var vm = await CreateAndInitializeAsync();

        Assert.Empty(_dialogs.Errors);
        Assert.Contains(vm.LogEntries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Initialize_WritesLogFile()
    {
        var log = new AppLog(Store.LogPath);

        var vm = await CreateAndInitializeAsync(log);

        var lines = File.ReadAllLines(Store.LogPath);
        Assert.EndsWith(TextFormat.Format(Strings.Log_AppStarted, vm.VersionText), lines[0]);
        Assert.EndsWith(Strings.Log_NoFiles, lines[1]);
    }

    [Fact]
    public async Task NasTexts_WithoutRootFoldersOnNas()
    {
        Store.SaveSettings(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods")));

        var vm = await CreateAndInitializeAsync();

        Assert.Equal(Strings.Main_NasStatus_NoGroups, vm.NasStatusText);
        Assert.Equal(Strings.Main_NasLastSync_Never, vm.NasLastSyncText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NasTexts_CountActiveFilesOfGroupsWithNas(bool automatic)
    {
        var sklep = _ws.CreateGroup("UKÁZKA 1", true, "A.ods", "B.ods", "Neaktivní.ods");
        sklep.Files[2].IsActive = false;
        var settings = TempWorkspace.CreateSettings(sklep, _ws.CreateGroup("Kancelář", false, "C.ods"));
        settings.AutoSyncToNas = automatic;
        settings.AutoSyncDelayMinutes = 7;
        Store.SaveSettings(settings);

        var vm = await CreateAndInitializeAsync();

        // After the start the automatic synchronization waits and the line says until when; after a synchronization nothing waits.
        if (automatic)
            await vm.SyncNasCommand.ExecuteAsync();
        Assert.Equal(
            automatic ? TextFormat.Format(Strings.Main_NasStatus_AutoOn, 7, 2) : TextFormat.Format(Strings.Main_NasStatus_AutoOff, 2),
            vm.NasStatusText);
    }

    [Fact]
    public async Task NasTexts_GroupWithNasWithoutFiles_CountsNone()
    {
        Store.SaveSettings(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", true)));

        var vm = await CreateAndInitializeAsync();

        Assert.Equal(TextFormat.Format(Strings.Main_NasStatus_AutoOff, 0), vm.NasStatusText);
    }

    [Fact]
    public async Task NasTexts_ShowTheLastFinishedSync()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "A.ods", "B.ods");
        Store.SaveSettings(TempWorkspace.CreateSettings(group));
        var last = new DateTime(2026, 11, 23, 19, 33, 0, DateTimeKind.Utc);
        var state = new SyncStateData();
        state.Nas.LastSyncUtc = last;
        Store.SaveState(state);

        var vm = await CreateAndInitializeAsync();

        Assert.Equal(
            TextFormat.Format(Strings.Main_NasLastSync, last.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)),
            vm.NasLastSyncText);
    }

    [Fact]
    public async Task OpenSettings_Saved_WritesFileAndRebuildsList()
    {
        var vm = await CreateAndInitializeAsync();
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods");
        _dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.Groups.Add(group);
            edited.FolderNames = FolderNames.Defaults(AppLanguage.English);
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Equal("Seznam", Assert.Single(vm.Files).Name);
        Assert.False(vm.HasNoFiles);
        Assert.Equal(TextFormat.Format(Strings.Main_NasStatus_AutoOff, 1), vm.NasStatusText);
        var saved = Store.LoadSettings(out _);
        Assert.Equal(group.Files[0].Id, Assert.Single(Assert.Single(saved.Groups).Files).Id);
        Assert.NotNull(saved.FolderNames);
        Assert.Equal(group.Id, Assert.Single(vm.Settings.Groups).Id);
        Assert.Contains(vm.LogEntries, e => e.Level == LogLevel.Success && e.Message == Strings.Log_SettingsSaved);
        Assert.False(vm.IsBusy);
        Assert.Empty(vm.BusyText);
    }

    [Fact]
    public async Task OpenSettings_Cancelled_KeepsEverything()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods");
        Store.SaveSettings(TempWorkspace.CreateSettings(group));
        var before = File.ReadAllText(Store.SettingsPath);
        var vm = await CreateAndInitializeAsync();

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Single(_dialogs.SettingsDialogs);
        Assert.Single(vm.Files);
        Assert.Equal(group.ServerRoot, vm.Settings.Groups[0].ServerRoot);
        Assert.Equal(before, File.ReadAllText(Store.SettingsPath));
    }

    [Fact]
    public async Task OpenSettings_GetsCopyOfCurrentSettings()
    {
        Store.SaveSettings(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods")));
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnEditSettings = (current, _) =>
        {
            current.Groups[0].Files.Clear();
            current.Groups.Clear();
            return null;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Single(vm.Settings.Groups[0].Files);
        Assert.Null(_dialogs.SettingsDialogs[0].Error);
    }

    public static TheoryData<string> ChangesOfThePaths => new()
    {
        "ServerRoot",
        "PcRoot",
        "FileName",
        "Working",
    };

    [Theory]
    [MemberData(nameof(ChangesOfThePaths))]
    public async Task OpenSettings_ChangedPathOnServerOrInWorking_DropsBaselineAndLogsIt(string change)
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods");
        var file = group.Files[0];
        Store.SaveSettings(TempWorkspace.CreateSettings(group));
        SaveBaseline(file.Id);
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            var editedGroup = edited.Groups[0];
            switch (change)
            {
                case "ServerRoot":
                    editedGroup.ServerRoot = Path.Combine(_ws.Server, "Přesunutý sklep");
                    break;
                case "PcRoot":
                    editedGroup.PcRoot = Path.Combine(_ws.Pc, "Jinde");
                    break;
                case "FileName":
                    editedGroup.Files[0].FileName = "Přejmenovaný.ods";
                    break;
                default:
                    edited.FolderNames = FolderNames.Defaults(AppLanguage.English);
                    edited.FolderNames.Working = "Rozpracované";
                    break;
            }
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.False(Store.LoadState(out _).Files.ContainsKey(file.Id));
        Assert.Contains(vm.LogEntries, e => e.Message == TextFormat.Format(Strings.Log_PathChanged, "Seznam"));
    }

    [Fact]
    public async Task OpenSettings_ChangesOnNasAndNames_KeepBaseline()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods");
        var file = group.Files[0];
        Store.SaveSettings(TempWorkspace.CreateSettings(group));
        SaveBaseline(file.Id);
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.Groups[0].Name = "Sklep elektro";
            edited.Groups[0].NasRoot = Path.Combine(_ws.Nas, "Jinde");
            edited.Groups[0].Files[0].DisplayName = "Nový název";
            edited.Groups[0].ServerRoot = group.ServerRoot.ToUpperInvariant() + Path.DirectorySeparatorChar;
            edited.FolderNames = FolderNames.Defaults(AppLanguage.English);
            edited.FolderNames.Current = "Poslední";
            edited.FolderNames.Backup = "Zálohy";
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.True(Store.LoadState(out _).Get(file.Id).HasBase);
        Assert.Equal("Nový název", vm.Files[0].Name);
        Assert.Equal("Sklep elektro", vm.Files[0].GroupName);
        Assert.DoesNotContain(vm.LogEntries, e => e.Message == TextFormat.Format(Strings.Log_PathChanged, "Nový název"));
    }

    [Fact]
    public async Task OpenSettings_RemovedFileAndGroup_DropTheirState()
    {
        var kept = _ws.CreateGroup("UKÁZKA 1", true, "A.ods", "B.ods");
        var removedGroup = _ws.CreateGroup("Kancelář", true, "C.ods");
        Store.SaveSettings(TempWorkspace.CreateSettings(kept, removedGroup));
        SaveBaseline(kept.Files[0].Id, kept.Files[1].Id, removedGroup.Files[0].Id);
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.Groups[0].Files.RemoveAt(1);
            edited.Groups.RemoveAt(1);
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Equal(new[] { kept.Files[0].Id }, Store.LoadState(out _).Files.Keys);
    }

    public static TheoryData<string> ChangesOfThePathsOfFolder => new()
    {
        "ServerRoot",
        "PcRoot",
        "Name",
    };

    /// <summary>A managed folder whose path on the server or on the PC changes loses the baselines of its files (docs/rozbor_m3b.md, 3.5).</summary>
    [Theory]
    [MemberData(nameof(ChangesOfThePathsOfFolder))]
    public async Task OpenSettings_ChangedPathOfManagedFolder_DropsBaselinesAndLogsIt(string change)
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods");
        group.ManagedFolders = [new ManagedFolder { Name = "Originals" }, new ManagedFolder { Name = "Nabídky" }];
        Store.SaveSettings(TempWorkspace.CreateSettings(group));
        SaveBaseline(group.Files[0].Id);
        SaveFolderBaselines(group.ManagedFolders[0].Id, group.ManagedFolders[1].Id);
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            var editedGroup = edited.Groups[0];
            switch (change)
            {
                case "ServerRoot":
                    editedGroup.ServerRoot = Path.Combine(_ws.Server, "Přesunutý sklep");
                    break;
                case "PcRoot":
                    editedGroup.PcRoot = Path.Combine(_ws.Pc, "Jinde");
                    break;
                default:
                    editedGroup.ManagedFolders[0].Name = "Fotky";
                    break;
            }
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        var state = Store.LoadState(out _);
        Assert.Null(state.FindFolder(group.ManagedFolders[0].Id));
        var name = change == "Name" ? "Fotky" : "Originals";
        Assert.Contains(vm.LogEntries, e => e.Message == TextFormat.Format(Strings.Log_FolderPathChanged, name));
        // A changed name moves only its folder; a changed root folder moves all folders of the group.
        Assert.Equal(change == "Name", state.FindFolder(group.ManagedFolders[1].Id) is not null);
    }

    [Fact]
    public async Task OpenSettings_ManagedFolderChangesOnNasAndInCase_KeepBaselines()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        group.ManagedFolders = [new ManagedFolder { Name = "Originals" }];
        var folderId = group.ManagedFolders[0].Id;
        Store.SaveSettings(TempWorkspace.CreateSettings(group));
        SaveFolderBaselines(folderId);
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.Groups[0].Name = "Sklep elektro";
            edited.Groups[0].NasRoot = Path.Combine(_ws.Nas, "Jinde");
            edited.Groups[0].ManagedFolders[0].Name = "ORIGINALS";
            edited.FolderNames = FolderNames.Defaults(AppLanguage.English);
            edited.FolderNames.Working = "Rozpracované";
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.NotNull(Store.LoadState(out _).FindFolder(folderId)?.Find("a.jpg"));
        Assert.DoesNotContain(vm.LogEntries, e => e.Message == TextFormat.Format(Strings.Log_FolderPathChanged, "ORIGINALS"));
    }

    [Fact]
    public async Task OpenSettings_RemovedManagedFolderAndGroup_DropTheirState()
    {
        var kept = _ws.CreateGroup("UKÁZKA 1");
        kept.ManagedFolders = [new ManagedFolder { Name = "Originals" }, new ManagedFolder { Name = "Nabídky" }];
        var removedGroup = _ws.CreateGroup("Kancelář");
        removedGroup.ManagedFolders = [new ManagedFolder { Name = "Faktury" }];
        Store.SaveSettings(TempWorkspace.CreateSettings(kept, removedGroup));
        SaveFolderBaselines(kept.ManagedFolders[0].Id, kept.ManagedFolders[1].Id, removedGroup.ManagedFolders[0].Id);
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.Groups[0].ManagedFolders.RemoveAt(1);
            edited.Groups.RemoveAt(1);
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Equal(new[] { kept.ManagedFolders[0].Id }, Store.LoadState(out _).Folders.Keys);
    }

    [Fact]
    public async Task OpenSettings_SaveFails_OpensWindowAgainWithValuesAndError()
    {
        Store.SaveSettings(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods")));
        var vm = await CreateAndInitializeAsync();
        var before = File.ReadAllText(Store.SettingsPath);
        // settings.json cannot be replaced while a folder of the same name is in its way.
        File.Delete(Store.SettingsPath);
        Directory.CreateDirectory(Store.SettingsPath);
        _dialogs.OnEditSettings = (current, error) =>
        {
            if (error is not null)
                return null;
            var edited = current.Clone();
            edited.Groups[0].Files[0].DisplayName = "Neuložený název";
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Equal(2, _dialogs.SettingsDialogs.Count);
        var (values, shownError) = _dialogs.SettingsDialogs[1];
        Assert.Equal("Neuložený název", values.Groups[0].Files[0].DisplayName);
        Assert.NotNull(shownError);
        Assert.StartsWith(TextFormat.Format(Strings.Settings_SaveFailed, string.Empty), shownError);
        Assert.Contains(vm.LogEntries, e => e.Level == LogLevel.Error && e.Message == shownError);
        Assert.Equal("Seznam", vm.Files[0].Name);
        Assert.Equal("Seznam", vm.Settings.Groups[0].Files[0].DisplayName);
        Assert.False(vm.IsBusy);
        Assert.NotEmpty(before);
    }

    [Fact]
    public async Task OpenSettings_SaveFailsThenSucceeds_SavesTheValues()
    {
        Store.SaveSettings(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods")));
        var vm = await CreateAndInitializeAsync();
        File.Delete(Store.SettingsPath);
        Directory.CreateDirectory(Store.SettingsPath);
        _dialogs.OnEditSettings = (current, error) =>
        {
            if (error is null)
            {
                var edited = current.Clone();
                edited.Groups[0].Files[0].DisplayName = "Druhý pokus";
                return edited;
            }

            // The user frees the way and saves again with the values the window got back.
            Directory.Delete(Store.SettingsPath);
            return current;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Equal(2, _dialogs.SettingsDialogs.Count);
        Assert.Equal("Druhý pokus", Assert.Single(Store.LoadSettings(out _).Groups[0].Files).DisplayName);
        Assert.Equal("Druhý pokus", vm.Files[0].Name);
    }

    [Fact]
    public async Task Log_NewestOnTopAndAtMostLimit()
    {
        var log = new AppLog(null);
        var vm = await CreateAndInitializeAsync(log);

        for (var i = 1; i <= MainViewModel.MaxLogEntries + 10; i++)
            log.Info($"Záznam {i}");

        Assert.Equal(MainViewModel.MaxLogEntries, vm.LogEntries.Count);
        Assert.Equal($"Záznam {MainViewModel.MaxLogEntries + 10}", vm.LogEntries[0].Message);
        Assert.Matches(@"^\d{2}:\d{2}:\d{2}$", vm.LogEntries[0].TimeText);
    }

    [Fact]
    public async Task OpenSettings_OtherLanguage_AsksAndRestarts()
    {
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnEditSettings = (current, _) => WithLanguage(current, "de");

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Equal(TextFormat.Format(Strings.Main_RestartForLanguage, Strings.App_Name), Assert.Single(_dialogs.Confirmations));
        Assert.Equal(1, _shell.Restarts);
        Assert.Equal("de", Store.LoadSettings(out _).Language);
    }

    [Fact]
    public async Task OpenSettings_OtherLanguageRestartDeclined_KeepsRunning()
    {
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnEditSettings = (current, _) => WithLanguage(current, "cs");
        _dialogs.OnConfirm = (_, _) => false;

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Single(_dialogs.Confirmations);
        Assert.Equal(0, _shell.Restarts);
        Assert.Equal("cs", Store.LoadSettings(out _).Language);
    }

    [Fact]
    public async Task OpenSettings_SameLanguage_DoesNotAsk()
    {
        Store.SaveSettings(new AppSettings { Language = "cs" });
        var vm = await CreateAndInitializeAsync(language: AppLanguage.Czech);
        _dialogs.OnEditSettings = (current, _) => current.Clone();

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Empty(_dialogs.Confirmations);
        Assert.Equal(0, _shell.Restarts);
    }

    [Fact]
    public async Task OpenSettings_LanguageTheApplicationAlreadyRunsIn_DoesNotAsk()
    {
        // Started with --lang de while English is saved; choosing German changes nothing on the screen.
        var vm = await CreateAndInitializeAsync(language: AppLanguage.German);
        _dialogs.OnEditSettings = (current, _) => WithLanguage(current, "de");

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Empty(_dialogs.Confirmations);
        Assert.Equal("de", Store.LoadSettings(out _).Language);
    }

    [Fact]
    public async Task OpenSettings_SaveFailed_DoesNotOfferRestart()
    {
        var vm = await CreateAndInitializeAsync();
        Directory.CreateDirectory(Store.SettingsPath);
        _dialogs.OnEditSettings = (current, error) => error is null ? WithLanguage(current, "de") : null;

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Empty(_dialogs.Confirmations);
        Assert.Equal(0, _shell.Restarts);
    }

    // ---------- Temporary mode: the working folders on the NAS (docs/rozbor_m1c.md, 5) ----------

    [Fact]
    public async Task WithoutTemporaryMode_HeadersAndButtonAsBefore()
    {
        Store.SaveSettings(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods")));

        var vm = await CreateAndInitializeAsync();

        Assert.Equal(Strings.Main_ServerSection, vm.ServerSectionHeader);
        Assert.Equal(Strings.Main_NasSection, vm.NasSectionHeader);
        Assert.Equal(Strings.Main_FilesGrid_Versions, vm.VersionsHeader);
        Assert.True(vm.ShowsSyncButton);
    }

    [Fact]
    public async Task TemporaryMode_HeadersTextsAndButton()
    {
        var settings = TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods"));
        settings.WorkingFoldersOnNas = true;
        Store.SaveSettings(settings);

        var vm = await CreateAndInitializeAsync();

        Assert.Equal(Strings.Main_ServerSection_OnNas, vm.ServerSectionHeader);
        Assert.Equal(Strings.Main_NasSection_TemporaryMode, vm.NasSectionHeader);
        Assert.Equal(Strings.Main_FilesGrid_Versions_OnNas, vm.VersionsHeader);
        Assert.False(vm.ShowsSyncButton);
        Assert.Equal(Strings.Main_NasStatus_WorkingOnNas, vm.NasStatusText);
        Assert.Equal(Strings.Main_NasStatus_SyncNotUsed, vm.NasLastSyncText);
    }

    [Fact]
    public async Task TemporaryMode_TooltipShowsTheWorkingFoldersOnNas()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods");
        var settings = TempWorkspace.CreateSettings(group);
        settings.WorkingFoldersOnNas = true;
        Store.SaveSettings(settings);

        var vm = await CreateAndInitializeAsync();

        var row = Assert.Single(vm.Files);
        Assert.Equal(
            new[]
            {
                (Strings.Folder_Place_Server, Strings.Folder_ServerMain, group.ServerRoot),
                ("", Strings.Folder_ServerBackup, Path.Combine(group.ServerRoot, "Backup")),
                (Strings.Folder_Place_Nas, Strings.Folder_Current, Path.Combine(group.PcRoot, "Current")),
                ("", Strings.Folder_Working, Path.Combine(group.PcRoot, "Working")),
                ("", Strings.Folder_Backup, Path.Combine(group.PcRoot, "Backup")),
                ("", Strings.Folder_Archive, Path.Combine(group.PcRoot, "Archive")),
            },
            row.Folders.Select(line => (line.PlaceText, line.FolderText, line.Path)));
        Assert.True(row.WorkingFoldersOnNas);
        Assert.False(row.ShowsNasNotSet);
    }

    [Fact]
    public async Task TemporaryMode_SwitchedInSettings_UpdatesTheWindowAndKeepsTheBaseline()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods");
        Store.SaveSettings(TempWorkspace.CreateSettings(group));
        SaveBaseline(group.Files[0].Id);
        var vm = await CreateAndInitializeAsync();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        _dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.WorkingFoldersOnNas = true;
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.True(Store.LoadSettings(out _).WorkingFoldersOnNas);
        Assert.Equal(Strings.Main_NasSection_TemporaryMode, vm.NasSectionHeader);
        Assert.Contains(nameof(MainViewModel.ServerSectionHeader), changed);
        Assert.Contains(nameof(MainViewModel.NasSectionHeader), changed);
        Assert.Contains(nameof(MainViewModel.VersionsHeader), changed);
        Assert.Contains(nameof(MainViewModel.ShowsSyncButton), changed);
        Assert.True(vm.Files[0].WorkingFoldersOnNas);
        Assert.True(Store.LoadState(out _).Get(group.Files[0].Id).HasBase);
        Assert.DoesNotContain(vm.LogEntries, e => e.Message == TextFormat.Format(Strings.Log_PathChanged, "Seznam"));
    }

    private static AppSettings WithLanguage(AppSettings current, string language)
    {
        var edited = current.Clone();
        edited.Language = language;
        return edited;
    }

    private void SaveBaseline(params Guid[] ids)
    {
        var state = new SyncStateData();
        foreach (var id in ids)
        {
            state.Get(id).BaseHash = "ABC";
            state.Get(id).ServerLength = 42;
            state.Get(id).ServerLastWriteUtc = DateTime.UtcNow.AddHours(-2);
        }
        Store.SaveState(state);
    }

    /// <summary>Adds a complete baseline of the file a.jpg to each managed folder; the state of the files stays.</summary>
    private void SaveFolderBaselines(params Guid[] folderIds)
    {
        var state = Store.LoadState(out _);
        var time = DateTime.UtcNow.AddHours(-2);
        foreach (var id in folderIds)
        {
            state.GetFolder(id).Files["a.jpg"] = new FolderFileBaseline
            {
                ServerLastWriteUtc = time,
                ServerLength = 42,
                PcLastWriteUtc = time,
                PcLength = 42,
                Hash = "ABC",
            };
        }
        Store.SaveState(state);
    }

    private MainViewModel Create(AppVersion? version = null, AppLog? log = null, AppLanguage? language = null, ServerSyncService? server = null, string? dataFolder = null)
    {
        var vm = new MainViewModel(
            version ?? new AppVersion("0.1.0", "1a2b3c4"),
            language ?? AppLanguage.English,
            Store,
            log ?? new AppLog(null),
            _dialogs,
            _shell,
            new ImmediateDispatcher(),
            new FakeDriveLookup(),
            server ?? Service(),
            dataFolder: dataFolder);
        _created.Add(vm);
        return vm;
    }

    private async Task<MainViewModel> CreateAndInitializeAsync(AppLog? log = null, AppLanguage? language = null, ServerSyncService? server = null)
    {
        var vm = Create(log: log, language: language, server: server);
        await vm.InitializeAsync();
        return vm;
    }

    /// <summary>The check on the disk of the workspace; <paramref name="exists"/> replaces Directory.Exists of the roots and folders.</summary>
    private static ServerSyncService Service(Func<string, bool>? exists = null, ICheckReader? reader = null, TimeSpan? probeTimeout = null) => new()
    {
        Reader = reader ?? new FileSystemCheckReader(),
        Processes = new FakeProcessList(),
        ProbeTimeout = probeTimeout ?? TimeSpan.FromSeconds(5),
        ReadTimeout = TimeSpan.FromSeconds(5),
        NewRound = exists is null ? timeout => new ReachabilityCache(timeout) : timeout => new ReachabilityCache(timeout, exists),
    };
}
