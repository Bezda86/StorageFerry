// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// The main window with a settings.json that the window Settings would refuse – damaged or edited by hand
/// (docs/bezpecnost.md, finding 9): the errors are in the log, nothing is downloaded, uploaded or synchronized until they
/// are corrected in Settings. Valid settings stop nothing, whatever is connected. Data only in a temporary folder
/// (CLAUDE.md, rule 8).
/// </summary>
public sealed class MainViewModelInvalidSettingsTests : NasWindowTests
{
    private static string SameNames => OperationFixture.SameNamesError;

    /// <summary>Backup has the name of Working: the yearly move before a new backup would take the working copies to the archive.</summary>
    private void SaveSameNames(int downloaded, Action<AppSettings>? change = null)
    {
        var settings = SaveGroup(downloaded, "Seznam.ods");
        settings.FolderNames = FolderNames.Defaults(AppLanguage.English);
        settings.FolderNames.Backup = settings.FolderNames.Working;
        change?.Invoke(settings);
        Store.SaveSettings(settings);
    }

    [Fact]
    public async Task AfterTheStart_EveryErrorIsInTheLog()
    {
        SaveSameNames(1, settings => settings.AutoSyncDelayMinutes = 0);

        var vm = await CreateAndInitializeAsync();

        var delay = Format(Strings.Settings_Error_AutoSyncDelayRange, AppSettings.MinAutoSyncDelayMinutes, AppSettings.MaxAutoSyncDelayMinutes);
        Assert.Equal(new[] { SameNames, delay, Strings.Log_SettingsInvalid }, vm.LogEntries.Where(entry => entry.Level == LogLevel.Error).Select(entry => entry.Message).Reverse());
        Assert.Equal(Strings.Main_NasStatus_SettingsInvalid, vm.NasStatusText);
        Assert.Empty(Dialogs.Errors);
        // Reading changes nothing, so the statuses are there as always.
        await vm.CheckServerCommand.ExecuteAsync();
        Assert.Equal(Strings.Status_Ok, Assert.Single(vm.Files).StatusText);
    }

    /// <summary>The buttons stay active and say in the log why nothing happens – before any preparation and any window.</summary>
    [Fact]
    public async Task NothingIsDownloadedUploadedOrSynced()
    {
        SaveSameNames(1);
        TempWorkspace.WriteFile(Pc("Working", "Seznam.ods"), "rozpracováno loni", Now.UtcDateTime.AddYears(-1));
        var vm = await CreateAndInitializeAsync();
        var before = Ws.DetailedSnapshot(Ws.Server, Ws.Pc, Ws.Nas);

        foreach (var command in new[] { vm.DownloadCommand, vm.UploadCommand, vm.SyncNasCommand })
        {
            var skip = vm.LogEntries.Count;
            Assert.True(command.CanExecute(null));
            await command.ExecuteAsync();
            Assert.Equal(new[] { Format(Strings.Log_OperationNotStarted, SameNames) }, Log(vm, skip));
        }

        Assert.Empty(Dialogs.DownloadWindows);
        Assert.Empty(Dialogs.UploadWindows);
        Assert.Equal(before, Ws.DetailedSnapshot(Ws.Server, Ws.Pc, Ws.Nas));
    }

    /// <summary>Nothing is watched and nothing waits – also with a delay nobody can wait for, which would stop the start.</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task TheAutomaticSync_DoesNotRun(int minutes)
    {
        SaveSameNames(1, settings =>
        {
            settings.AutoSyncToNas = true;
            settings.AutoSyncDelayMinutes = minutes;
        });

        var vm = await CreateAndInitializeAsync();
        Clock.Advance(TimeSpan.FromHours(5));
        await EndOf(vm.LastAutoSync);

        Assert.Empty(Watchers.All);
        Assert.Equal(Strings.Main_NasStatus_SettingsInvalid, vm.NasStatusText);
        Assert.False(Directory.Exists(Group.NasRoot));
    }

    [Fact]
    public async Task AfterTheCorrectionInSettings_EverythingRuns()
    {
        SaveSameNames(0, settings => settings.AutoSyncToNas = true);
        var vm = await CreateAndInitializeAsync();
        Dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.FolderNames!.Backup = "Backup";
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();
        Assert.Equal(Format(Strings.Main_NasStatus_Next, Local(Now.AddMinutes(5), "t")), vm.NasStatusText);
        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal(File.ReadAllText(Server("Seznam.ods")), File.ReadAllText(Pc("Working", "Seznam.ods")));
        Assert.Equal(File.ReadAllText(Server("Seznam.ods")), File.ReadAllText(Nas("Working", "Seznam.ods")));
        TempWorkspace.WriteFile(Pc("Working", "Seznam.ods"), "v2", DateTime.UtcNow);
        await vm.UploadCommand.ExecuteAsync();
        Assert.Equal("v2", File.ReadAllText(Server("Seznam.ods")));
    }

    // ------------------------------------------------------------------ Valid settings without the VPN and the NAS

    /// <summary>
    /// The company server and the NAS mapped to letters Windows does not know now: the window would not save these settings
    /// at this moment, but they were saved with both connected. Everything runs as before and says what does not answer.
    /// </summary>
    [Fact]
    public async Task WithoutTheVpnAndTheNas_EverythingStartsAsBefore()
    {
        var settings = SaveGroup(1, "Seznam.ods");
        settings.AutoSyncToNas = true;
        Group.ServerRoot = @"P:\UKÁZKA 1";
        Group.NasRoot = @"U:\UKÁZKA 1";
        Store.SaveSettings(settings);
        Assert.Empty(settings.Validate(new FakeDriveLookup().Network("P", @"\\server\Sklep").Network("U", @"\\NAS\Kopie")));
        Drives.Drive("P", DriveType.NoRootDirectory).Drive("U", DriveType.NoRootDirectory);
        Assert.NotEmpty(settings.Validate(Drives));

        var vm = await CreateAndInitializeAsync(NasService(ExistsOnlyInTheWorkspace), ServerService(ExistsOnlyInTheWorkspace));
        Assert.Equal(Format(Strings.Main_NasStatus_Next, Local(Now.AddMinutes(5), "t")), vm.NasStatusText);
        await vm.DownloadCommand.ExecuteAsync();
        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Single(Dialogs.DownloadWindows);
        Assert.Equal(Format(Strings.Log_NasUnavailable, @"U:\", 5), vm.LogEntries[0].Message);
        Assert.DoesNotContain(vm.LogEntries, entry => entry.Level == LogLevel.Error);
    }

    /// <summary>Only the NAS is off: files go from the company and back.</summary>
    [Fact]
    public async Task WithoutTheNas_FilesAreDownloadedAndUploaded()
    {
        var settings = SaveGroup(0, "Seznam.ods");
        Group.NasRoot = @"U:\UKÁZKA 1";
        Store.SaveSettings(settings);
        Drives.Drive("U", DriveType.NoRootDirectory);
        Assert.NotEmpty(settings.Validate(Drives));
        var vm = await CreateAndInitializeAsync(NasService(ExistsOnlyInTheWorkspace), ServerService(ExistsOnlyInTheWorkspace));

        await vm.DownloadCommand.ExecuteAsync();
        Assert.Equal(File.ReadAllText(Server("Seznam.ods")), File.ReadAllText(Pc("Working", "Seznam.ods")));
        TempWorkspace.WriteFile(Pc("Working", "Seznam.ods"), "v2", DateTime.UtcNow);
        await vm.UploadCommand.ExecuteAsync();

        Assert.Equal("v2", File.ReadAllText(Server("Seznam.ods")));
        Assert.DoesNotContain(vm.LogEntries, entry => entry.Level == LogLevel.Error);
    }

    /// <summary>Only the way to the workspace and what is in it: no other drive of this computer is touched, whatever letters it has.</summary>
    private bool ExistsOnlyInTheWorkspace(string path) =>
        (path.StartsWith(Ws.Root, StringComparison.OrdinalIgnoreCase) || Ws.Root.StartsWith(path, StringComparison.OrdinalIgnoreCase)) && Directory.Exists(path);
}
