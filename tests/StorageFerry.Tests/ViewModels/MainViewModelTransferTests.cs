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
/// Download from company and Upload to company in the main window (docs/rozbor_m3.md, 2.3 and 16; reference:
/// MainViewModelTests – DownloadThenUpload, Upload_Cancelled …): the windows, the question, the progress, the log and the
/// statuses after the operation. Data only in a temporary folder (CLAUDE.md, rule 8).
/// </summary>
public sealed class MainViewModelTransferTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeShell _shell = new();
    private readonly FakeDriveLookup _drives = new();
    private readonly List<MainViewModel> _created = [];

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        _ws.Dispose();
    }

    private AppDataStore Store => new(_ws.AppData);

    private FolderGroup Group { get; set; } = null!;

    private string Server(string name) => Path.Combine(Group.ServerRoot, name);

    private string Working(string name) => Path.Combine(Group.PcRoot, "Working", name);

    /// <summary>A group with the files saved in settings.json and the first <paramref name="downloaded"/> files downloaded.</summary>
    private void SaveGroup(int downloaded, params string[] files)
    {
        Group = _ws.CreateGroup("UKÁZKA 1", false, files);
        Store.SaveSettings(TempWorkspace.CreateSettings(Group));
        var state = new SyncStateData();
        foreach (var file in Group.Files.Take(downloaded))
            Baselines.Download(Group, file, state);
        Store.SaveState(state);
    }

    private ServerSyncService Service() => new()
    {
        Reader = new FileSystemCheckReader(),
        Processes = new FakeProcessList(),
        ProbeTimeout = TimeSpan.FromSeconds(5),
        ReadTimeout = TimeSpan.FromSeconds(5),
        FinalCheckGap = TimeSpan.Zero,
        RenamePause = TimeSpan.FromMilliseconds(20),
        LocalTempFolder = Path.Combine(_ws.Root, "localtemp"),
    };

    private async Task<MainViewModel> CreateAndInitializeAsync()
    {
        var vm = new MainViewModel(new AppVersion("0.3.0", "1a2b3c4"), AppLanguage.English, Store, new AppLog(null), _dialogs, _shell, new ImmediateDispatcher(), _drives, Service());
        _created.Add(vm);
        await vm.InitializeAsync();
        return vm;
    }

    private static bool Logged(MainViewModel vm, string message) => vm.LogEntries.Any(entry => entry.Message == message);

    [Fact]
    public async Task DownloadThenUpload_WritesTheServerAfterTheConfirmation()
    {
        SaveGroup(0, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();

        await vm.DownloadCommand.ExecuteAsync();
        Assert.Equal(File.ReadAllText(Server("Seznam.ods")), File.ReadAllText(Working("Seznam.ods")));
        Assert.Equal(Strings.Status_Ok, vm.Files[0].StatusText);
        Assert.StartsWith("↓ ", vm.Files[0].LastSyncText, StringComparison.Ordinal);

        TempWorkspace.WriteFile(Working("Seznam.ods"), "v2", DateTime.UtcNow);
        await vm.UploadCommand.ExecuteAsync();

        Assert.Single(_dialogs.UploadWindows);
        Assert.Equal("v2", File.ReadAllText(Server("Seznam.ods")));
        Assert.Equal(Strings.Status_Ok, vm.Files[0].StatusText);
        Assert.StartsWith("↑ ", vm.Files[0].LastSyncText, StringComparison.Ordinal);
        Assert.False(vm.IsBusy);
        Assert.True(Store.LoadState(out _).Find(Group.Files[0].Id)!.HasBase);
    }

    [Fact]
    public async Task Download_WindowShowsAllFiles_CheckedByTheirStatus()
    {
        SaveGroup(1, "Seznam.ods", "Stav.ods");
        TempWorkspace.WriteFile(Server("Seznam.ods"), "kolega", DateTime.UtcNow.AddMinutes(-5));
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnChooseDownload = _ => false;

        await vm.DownloadCommand.ExecuteAsync();

        var window = Assert.Single(_dialogs.DownloadWindows);
        Assert.Equal(new[] { "Seznam", "Stav" }, window.Items.Select(item => item.Name));
        Assert.All(window.Items, item => Assert.True(item.IsSelected));
        Assert.True(Logged(vm, Strings.Log_Download_Cancelled));
    }

    [Fact]
    public async Task Download_Cancelled_WritesNothing()
    {
        SaveGroup(0, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        var before = _ws.Snapshot();
        _dialogs.OnChooseDownload = _ => false;

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal(before.Where(path => !path.StartsWith("appdata", StringComparison.Ordinal)), _ws.Snapshot().Where(path => !path.StartsWith("appdata", StringComparison.Ordinal)));
        Assert.False(File.Exists(Working("Seznam.ods")));
    }

    [Fact]
    public async Task Download_LocalChangesDeclined_KeepsTheWorkingCopy()
    {
        SaveGroup(1, "Seznam.ods");
        TempWorkspace.WriteFile(Working("Seznam.ods"), "rozpracováno", DateTime.UtcNow);
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnChooseDownload = window =>
        {
            window.Items[0].IsSelected = true;
            window.ConfirmCommand.Execute(null);
            return true;
        };
        _dialogs.OnConfirm = (_, _) => false;

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal("rozpracováno", File.ReadAllText(Working("Seznam.ods")));
        var question = Assert.Single(_dialogs.Confirmations);
        Assert.Equal(TextFormat.Format(Strings.Download_OverwriteQuestion, "Seznam", "Backup"), question);
        Assert.True(Logged(vm, TextFormat.Format(Strings.Log_Download_Kept, "Seznam")));
    }

    [Fact]
    public async Task Download_LocalChangesConfirmed_BacksUpAndOverwrites()
    {
        SaveGroup(1, "Seznam.ods");
        TempWorkspace.WriteFile(Working("Seznam.ods"), "rozpracováno", DateTime.UtcNow);
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnChooseDownload = window =>
        {
            window.Items[0].IsSelected = true;
            window.ConfirmCommand.Execute(null);
            return true;
        };

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal(File.ReadAllText(Server("Seznam.ods")), File.ReadAllText(Working("Seznam.ods")));
        Assert.Contains(Directory.GetFiles(Path.Combine(Group.PcRoot, "Backup")), path => File.ReadAllText(path) == "rozpracováno");
    }

    [Fact]
    public async Task Upload_Cancelled_DoesNotTouchTheServer()
    {
        SaveGroup(1, "Seznam.ods");
        TempWorkspace.WriteFile(Working("Seznam.ods"), "v2", DateTime.UtcNow);
        var vm = await CreateAndInitializeAsync();
        var server = _ws.DetailedSnapshot(_ws.Server);
        _dialogs.OnConfirmUpload = _ => false;

        await vm.UploadCommand.ExecuteAsync();

        Assert.Equal(server, _ws.DetailedSnapshot(_ws.Server));
        Assert.True(Logged(vm, Strings.Log_Upload_Cancelled));
    }

    [Fact]
    public async Task Upload_WithoutChanges_ShowsAMessageInsteadOfTheWindow()
    {
        SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();

        await vm.UploadCommand.ExecuteAsync();

        Assert.Empty(_dialogs.UploadWindows);
        Assert.Equal(Strings.Main_NothingToUpload, Assert.Single(_dialogs.Infos));
    }

    [Fact]
    public async Task Upload_LockedFile_IsOfferedAsBlocked()
    {
        SaveGroup(1, "Seznam.ods");
        TempWorkspace.WriteFile(Working("Seznam.ods"), "v2", DateTime.UtcNow);
        TempWorkspace.CreateLibreOfficeLock(Server("Seznam.ods"), "Kája Novák", "PC-SKLEP");
        var vm = await CreateAndInitializeAsync();
        var before = File.ReadAllText(Server("Seznam.ods"));

        await vm.UploadCommand.ExecuteAsync();

        var offered = Assert.Single(Assert.Single(_dialogs.UploadWindows).Items);
        Assert.False(offered.CanUpload);
        Assert.Contains("Kája Novák", offered.Reason, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Server("Seznam.ods")));
    }

    [Fact]
    public async Task Buttons_AreActiveWithFiles_AndInactiveDuringAnOperation()
    {
        SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        bool? downloadDuring = null;
        bool? uploadDuring = null;
        bool? checkDuring = null;
        _dialogs.OnChooseDownload = _ =>
        {
            downloadDuring = vm.DownloadCommand.CanExecute(null);
            uploadDuring = vm.UploadCommand.CanExecute(null);
            checkDuring = vm.CheckServerCommand.CanExecute(null);
            return false;
        };

        Assert.True(vm.DownloadCommand.CanExecute(null));
        Assert.True(vm.UploadCommand.CanExecute(null));
        await vm.DownloadCommand.ExecuteAsync();

        Assert.False(downloadDuring);
        Assert.False(uploadDuring);
        Assert.False(checkDuring);
        Assert.True(vm.DownloadCommand.CanExecute(null));
    }

    [Fact]
    public async Task Buttons_WithoutFiles_AreInactive()
    {
        var vm = await CreateAndInitializeAsync();

        Assert.False(vm.DownloadCommand.CanExecute(null));
        Assert.False(vm.UploadCommand.CanExecute(null));
    }

    [Fact]
    public async Task ToolTips_NameTheFoldersOfTheSettings()
    {
        SaveGroup(0, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();

        Assert.Equal(TextFormat.Format(Strings.Main_Download_ToolTip, "Current", "Working", "Backup"), vm.DownloadToolTip);
        Assert.Equal(TextFormat.Format(Strings.Main_Upload_ToolTip, "Backup"), vm.UploadToolTip);
    }

    [Fact]
    public async Task Progress_ShowsThePreparationAndTheDownload()
    {
        SaveGroup(0, "Seznam.ods", "Stav.ods");
        var vm = await CreateAndInitializeAsync();
        var texts = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.BusyText) && vm.BusyText.Length > 0)
                texts.Add(vm.BusyText);
        };

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Contains(TextFormat.Format(Strings.Main_Busy_PreparingDownload, 2, 2), texts);
        Assert.Contains(TextFormat.Format(Strings.Main_Busy_Downloading, 2, 2), texts);
        Assert.True(Logged(vm, TextFormat.Format(Strings.Log_DownloadDone, TextFormat.Format(Strings.Log_Summary_Done, 2))));
    }

    [Fact]
    public async Task WorkingFoldersOnAServer_TheOperationDoesNotStart()
    {
        SaveGroup(0, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();
        _dialogs.OnChooseDownload = window =>
        {
            // While the window is open, the drive of the root folder on the PC turns out to be a network drive (rule 5).
            _drives.Network(_ws.Root[..1], @"\\NAS\Data");
            window.ConfirmCommand.Execute(null);
            return true;
        };

        await vm.DownloadCommand.ExecuteAsync();

        Assert.False(File.Exists(Working("Seznam.ods")));
        Assert.Contains(vm.LogEntries, entry => entry.Level == LogLevel.Error && entry.Message.EndsWith(Strings.Log_OperationNotStarted[4..], StringComparison.Ordinal));
    }

    [Fact]
    public async Task LeftoverTemporaryFiles_AreLoggedOncePerRun()
    {
        SaveGroup(1, "Seznam.ods");
        var leftover = Path.Combine(Group.PcRoot, "Working", TempFiles.NameFor("Seznam.ods"));
        TempWorkspace.WriteFile(leftover, "přerušeno", DateTime.UtcNow.AddHours(-1));
        var vm = await CreateAndInitializeAsync();

        await vm.CheckServerCommand.ExecuteAsync();

        var expected = TextFormat.Format(Strings.Log_TempLeftover, Path.Combine(Group.PcRoot, "Working"), Path.GetFileName(leftover), Strings.App_Name);
        Assert.Single(vm.LogEntries, entry => entry.Message == expected && entry.Level == LogLevel.Warning);
        Assert.True(File.Exists(leftover));
    }
}
