// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// The check in the main window (M2, docs/rozbor_m2.md; reference: MainViewModelTests): after the start, Check server,
/// one operation at a time with its progress, the question when closing, the log and Open both folders.
/// Data only in a temporary folder.
/// </summary>
public sealed class MainViewModelCheckTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeShell _shell = new();
    private readonly HangingPaths _hanging = new();
    private readonly List<MainViewModel> _created = [];

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        _hanging.Dispose();
        _ws.Dispose();
    }

    private AppDataStore Store => new(_ws.AppData);

    private static string Working(FolderGroup group, string name = "") => Path.Combine(group.PcRoot, "Working", name);

    private static string Server(FolderGroup group, string name) => Path.Combine(group.ServerRoot, name);

    /// <summary>A group with its files saved in settings.json and the first <paramref name="downloaded"/> files downloaded (baseline in state.json).</summary>
    private FolderGroup SaveGroup(int downloaded, params string[] files)
    {
        var group = _ws.CreateGroup("UKÁZKA 1", false, files);
        Store.SaveSettings(TempWorkspace.CreateSettings(group));
        var state = new SyncStateData();
        foreach (var file in group.Files.Take(downloaded))
            Baselines.Download(group, file, state);
        Store.SaveState(state);
        return group;
    }

    private static ServerSyncService Service(Func<string, bool>? exists = null, ICheckReader? reader = null, TimeSpan? probeTimeout = null) => new()
    {
        Reader = reader ?? new FileSystemCheckReader(),
        Processes = new FakeProcessList(),
        ProbeTimeout = probeTimeout ?? TimeSpan.FromSeconds(5),
        ReadTimeout = TimeSpan.FromSeconds(5),
        NewRound = exists is null ? timeout => new ReachabilityCache(timeout) : timeout => new ReachabilityCache(timeout, exists),
    };

    private async Task<MainViewModel> CreateAndInitializeAsync(ServerSyncService? server = null)
    {
        var vm = new MainViewModel(new AppVersion("0.2.0", "1a2b3c4"), AppLanguage.English, Store, new AppLog(null), _dialogs, _shell, new ImmediateDispatcher(), new FakeDriveLookup(), server ?? Service());
        _created.Add(vm);
        await vm.InitializeAsync();
        return vm;
    }

    private static List<string> Messages(MainViewModel vm, string message) => vm.LogEntries.Where(e => e.Message == message).Select(e => e.Message).ToList();

    // ---------- After the start and Check server ----------

    [Fact]
    public async Task Tooltips_OfCheckServerAndOpenFolders()
    {
        SaveGroup(0, "Seznam.ods");

        var vm = await CreateAndInitializeAsync();

        Assert.Equal(Strings.Main_CheckServer_ToolTip, vm.CheckServerToolTip);
        Assert.Equal(TextFormat.Format(Strings.Main_OpenFolders_ToolTip, "Working"), vm.OpenFoldersToolTip);
    }

    [Fact]
    public async Task Initialize_ChecksTheWorkingFoldersButNotTheServer()
    {
        var group = SaveGroup(1, "Seznam.ods", "Karty.xlsx");
        TempWorkspace.WriteFile(Working(group, "Seznam.ods"), "upraveno na PC", DateTime.UtcNow);
        var probed = new ConcurrentQueue<string>();

        var vm = await CreateAndInitializeAsync(Service(exists: path =>
        {
            probed.Enqueue(path);
            return Directory.Exists(path);
        }));

        Assert.Equal(Strings.Status_ModifiedNotChecked, vm.Files[0].StatusText);
        Assert.Equal(FileStatusKind.Info, vm.Files[0].Kind);
        Assert.Equal(Strings.Check_ModifiedNotChecked, vm.Files[0].Detail);
        Assert.Equal("– / ?", vm.Files[0].VersionText);
        Assert.Equal(Strings.Status_NotDownloaded, vm.Files[1].StatusText);
        Assert.DoesNotContain(probed, path => path.StartsWith(_ws.Server, StringComparison.OrdinalIgnoreCase));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task CheckServer_ShowsWhoHasTheFileOpen()
    {
        var group = SaveGroup(1, "Seznam.ods");
        TempWorkspace.CreateLibreOfficeLock(Server(group, "Seznam.ods"), "Kája Novák", "PC-SKLEP", DateTime.Now);
        var vm = await CreateAndInitializeAsync();

        await vm.CheckServerCommand.ExecuteAsync();

        var row = Assert.Single(vm.Files);
        Assert.Equal(Strings.Status_Locked, row.StatusText);
        Assert.Equal(FileStatusKind.Error, row.Kind);
        Assert.Contains("Kája Novák", row.Detail, StringComparison.Ordinal);
        Assert.Contains("PC-SKLEP", row.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckServer_WritesTheSummaryToTheLog()
    {
        SaveGroup(1, "Seznam.ods", "Karty.xlsx");
        var vm = await CreateAndInitializeAsync();

        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal(Strings.Status_Ok, vm.Files[0].StatusText);
        Assert.Equal(
            TextFormat.Format(Strings.Log_CheckServerDone, string.Join(", ",
                TextFormat.Format(Strings.Log_CheckSummaryItem, Strings.Status_Ok, 1),
                TextFormat.Format(Strings.Log_CheckSummaryItem, Strings.Status_NotDownloaded, 1))),
            vm.LogEntries[0].Message);
    }

    [Fact]
    public async Task CheckServer_TemporaryMode_StatusesSayNas()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods");
        group.PcRoot = Path.Combine(_ws.Nas, "UKÁZKA 1");
        var settings = TempWorkspace.CreateSettings(group);
        settings.WorkingFoldersOnNas = true;
        Store.SaveSettings(settings);
        var state = new SyncStateData();
        Baselines.Download(group, group.Files[0], state);
        Store.SaveState(state);
        File.Delete(Working(group, "Seznam.ods"));
        var vm = await CreateAndInitializeAsync();

        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal(Strings.Status_PcFileMissing_OnNas, vm.Files[0].StatusText);
    }

    [Fact]
    public async Task DuringACheck_ButtonsAreInactiveAndClosingAsks()
    {
        var group = SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync(Service(exists: _hanging.Under(group.ServerRoot), probeTimeout: TimeSpan.FromSeconds(20)));

        var check = vm.CheckServerCommand.ExecuteAsync();

        Assert.True(vm.IsBusy);
        Assert.False(vm.CheckServerCommand.CanExecute(null));
        Assert.False(vm.OpenSettingsCommand.CanExecute(null));
        _dialogs.OnConfirm = (_, _) => false;
        Assert.False(vm.ConfirmClose());
        _dialogs.OnConfirm = (_, _) => true;
        Assert.True(vm.ConfirmClose());
        Assert.Equal(
            new[] { TextFormat.Format(Strings.Main_CloseDuringOperation, Strings.App_Name), TextFormat.Format(Strings.Main_CloseDuringOperation, Strings.App_Name) },
            _dialogs.Confirmations);

        _hanging.Release();
        await check;

        Assert.False(vm.IsBusy);
        Assert.True(vm.CheckServerCommand.CanExecute(null));
        Assert.True(vm.ConfirmClose());
        Assert.Equal(2, _dialogs.Confirmations.Count);
    }

    [Fact]
    public async Task CheckServer_ShowsTheNumberOfTheFileInTheProgress()
    {
        SaveGroup(0, "Seznam.ods", "Karty.xlsx");
        var vm = await CreateAndInitializeAsync();
        var shown = new ConcurrentQueue<string>();
        var maximum = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.BusyText))
                shown.Enqueue(vm.BusyText);
            if (e.PropertyName == nameof(MainViewModel.ProgressMaximum) && vm.ProgressMaximum > 0)
                maximum = vm.ProgressMaximum;
        };

        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Contains(TextFormat.Format(Strings.Main_Busy_CheckingServer, 1, 2), shown);
        Assert.Contains(TextFormat.Format(Strings.Main_Busy_CheckingServer, 2, 2), shown);
        Assert.Equal(2, maximum);
        Assert.Empty(vm.BusyText);
        Assert.True(vm.IsProgressIndeterminate);
    }

    [Fact]
    public async Task UnmanagedFiles_OnceAndAgainWhenTheListChanges()
    {
        var group = SaveGroup(1, "Seznam.ods");
        TempWorkspace.WriteFile(Working(group, "Seznam (1).ods"), "kopie");
        var vm = await CreateAndInitializeAsync();
        var first = TextFormat.Format(Strings.Log_Unmanaged, "UKÁZKA 1", "Working", 1, "Seznam (1).ods");

        Assert.Single(Messages(vm, first));
        await vm.CheckServerCommand.ExecuteAsync();
        Assert.Single(Messages(vm, first));

        TempWorkspace.WriteFile(Working(group, "Souhrn 2026-10.ods"), "minulý měsíc");
        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Single(Messages(vm, TextFormat.Format(Strings.Log_Unmanaged, "UKÁZKA 1", "Working", 2, "Seznam (1).ods, Souhrn 2026-10.ods")));
        Assert.Equal(LogLevel.Info, vm.LogEntries.First(e => e.Message.StartsWith("UKÁZKA 1", StringComparison.Ordinal)).Level);
    }

    [Fact]
    public async Task UnmanagedFiles_AtMostTenNames()
    {
        var group = SaveGroup(1, "Seznam.ods");
        for (var i = 1; i <= 12; i++)
            TempWorkspace.WriteFile(Working(group, $"Kopie {i:00}.ods"), "kopie");

        var vm = await CreateAndInitializeAsync();

        var names = string.Join(", ", Enumerable.Range(1, 10).Select(i => $"Kopie {i:00}.ods")) + " " + TextFormat.Format(Strings.Log_Unmanaged_More, 2);
        Assert.Single(Messages(vm, TextFormat.Format(Strings.Log_Unmanaged, "UKÁZKA 1", "Working", 12, names)));
    }

    [Fact]
    public async Task RootsThatDoNotAnswer_AreLoggedOncePerRound()
    {
        SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync(Service(exists: _hanging.Everything(), probeTimeout: TimeSpan.FromMilliseconds(200)));
        var root = Path.GetPathRoot(_ws.Root)!;

        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal(Strings.Status_WorkingFoldersUnavailable_Disk, vm.Files[0].StatusText);
        Assert.Single(Messages(vm, TextFormat.Format(Strings.Log_ServerUnavailable, root, 1)));
        // Once after the start and once after Check server.
        Assert.Equal(2, Messages(vm, TextFormat.Format(Strings.Check_WorkingFoldersUnavailable_Disk, root, 1)).Count);
        Assert.All(vm.LogEntries.Where(e => e.Message.Contains(root, StringComparison.Ordinal)), e => Assert.Equal(LogLevel.Warning, e.Level));
    }

    [Fact]
    public async Task FileThatCannotBeChecked_IsLoggedAsError()
    {
        var group = SaveGroup(1, "Seznam.ods");
        using var reader = new HangingCheckReader();
        reader.Fail(Working(group, "Seznam.ods"), new UnauthorizedAccessException("Přístup odepřen."));

        var vm = await CreateAndInitializeAsync(Service(reader: reader));

        Assert.Equal(Strings.Status_Error, vm.Files[0].StatusText);
        Assert.Contains(vm.LogEntries, e => e.Level == LogLevel.Error && e.Message == TextFormat.Format(Strings.Log_CheckFailed, "Seznam", "Přístup odepřen."));
    }

    [Fact]
    public async Task Check_DoesNotSaveTheState()
    {
        SaveGroup(1, "Seznam.ods");
        var before = File.ReadAllBytes(Store.StatePath);
        var time = File.GetLastWriteTimeUtc(Store.StatePath);
        var vm = await CreateAndInitializeAsync();

        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal(before, File.ReadAllBytes(Store.StatePath));
        Assert.Equal(time, File.GetLastWriteTimeUtc(Store.StatePath));
    }

    [Fact]
    public async Task Check_WithoutStateFile_CreatesNone()
    {
        Store.SaveSettings(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods")));
        var vm = await CreateAndInitializeAsync();

        await vm.CheckServerCommand.ExecuteAsync();

        Assert.False(File.Exists(Store.StatePath));
    }

    [Fact]
    public async Task AfterSavingTheSettings_TheWorkingFoldersAreCheckedAgain()
    {
        var vm = await CreateAndInitializeAsync();
        var group = _ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods");
        TempWorkspace.WriteFile(Working(group, "Seznam.ods"), "ruční kopie");
        _dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.Groups.Add(group);
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Equal(Strings.Status_NotDownloaded, vm.Files[0].StatusText);
        Assert.Equal(Strings.Check_NotDownloaded_WorkingExists, vm.Files[0].Detail);
    }

    [Fact]
    public async Task LastSync_ShowsTheDownloadOfTheBaseline()
    {
        SaveGroup(1, "Seznam.ods");

        var vm = await CreateAndInitializeAsync();

        Assert.StartsWith("↓ ", vm.Files[0].LastSyncText, StringComparison.Ordinal);
        Assert.StartsWith(TextFormat.Format(Strings.Main_LastSync_Downloaded, string.Empty), vm.Files[0].LastSyncToolTip, StringComparison.Ordinal);
    }

    // ---------- Open both folders ----------

    [Fact]
    public async Task OpenFolders_OpensTheMainFolderAndWorkingWithTheFileSelected()
    {
        var group = SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();

        Assert.True(vm.OpenFoldersCommand.CanExecute(null));
        await vm.OpenFoldersCommand.ExecuteAsync();

        Assert.Equal(new[] { Server(group, "Seznam.ods"), Working(group, "Seznam.ods") }, _shell.Opened);
    }

    [Fact]
    public async Task OpenFolders_WithSeveralFiles_NeedsASelectedRow()
    {
        var group = SaveGroup(2, "Seznam.ods", "Karty.xlsx");
        var vm = await CreateAndInitializeAsync();
        var raised = 0;
        vm.OpenFoldersCommand.CanExecuteChanged += (_, _) => raised++;

        Assert.False(vm.OpenFoldersCommand.CanExecute(null));
        vm.SelectedFile = vm.Files[1];
        Assert.True(vm.OpenFoldersCommand.CanExecute(null));
        Assert.Equal(1, raised);

        await vm.OpenFoldersCommand.ExecuteAsync();

        Assert.Equal(new[] { Server(group, "Karty.xlsx"), Working(group, "Karty.xlsx") }, _shell.Opened);
    }

    [Fact]
    public async Task OpenFolders_WorkingNotCreatedYet_SaysSoAndCreatesNothing()
    {
        var group = SaveGroup(0, "Seznam.ods");
        var vm = await CreateAndInitializeAsync();

        await vm.OpenFoldersCommand.ExecuteAsync();

        Assert.Equal(new[] { Server(group, "Seznam.ods") }, _shell.Opened);
        Assert.Contains(vm.LogEntries, e => e.Level == LogLevel.Info && e.Message == TextFormat.Format(Strings.Check_FolderNotCreatedYet, Working(group).TrimEnd('\\')));
        Assert.False(Directory.Exists(Working(group)));
    }

    [Fact]
    public async Task OpenFolders_WorkingCopyMissing_OpensTheFolder()
    {
        var group = SaveGroup(1, "Seznam.ods");
        File.Delete(Working(group, "Seznam.ods"));
        var vm = await CreateAndInitializeAsync();

        await vm.OpenFoldersCommand.ExecuteAsync();

        Assert.Equal(new[] { Server(group, "Seznam.ods"), Working(group).TrimEnd('\\') }, _shell.Opened);
    }

    [Fact]
    public async Task OpenFolders_MainFolderMissing_IsAWarning()
    {
        var group = SaveGroup(1, "Seznam.ods");
        Directory.Delete(group.ServerRoot, recursive: true);
        var vm = await CreateAndInitializeAsync();

        await vm.OpenFoldersCommand.ExecuteAsync();

        Assert.Equal(new[] { Working(group, "Seznam.ods") }, _shell.Opened);
        Assert.Contains(vm.LogEntries, e => e.Level == LogLevel.Warning && e.Message == TextFormat.Format(Strings.Check_ServerMainFolderMissing, group.ServerRoot));
    }

    [Fact]
    public async Task OpenFolders_FolderThatDoesNotAnswer_IsLoggedWithinTheLimit()
    {
        var group = SaveGroup(1, "Seznam.ods");
        var vm = await CreateAndInitializeAsync(Service(exists: _hanging.Under(group.ServerRoot), probeTimeout: TimeSpan.FromMilliseconds(200)));

        await vm.OpenFoldersCommand.ExecuteAsync();

        Assert.Equal(new[] { Working(group, "Seznam.ods") }, _shell.Opened);
        Assert.Contains(vm.LogEntries, e => e.Level == LogLevel.Warning && e.Message == TextFormat.Format(Strings.Log_FolderUnavailable, group.ServerRoot, 1));
    }

    [Fact]
    public async Task OpenFolders_TemporaryMode_OpensWorkingOnTheNas()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods");
        group.PcRoot = Path.Combine(_ws.Nas, "UKÁZKA 1");
        var settings = TempWorkspace.CreateSettings(group);
        settings.WorkingFoldersOnNas = true;
        Store.SaveSettings(settings);
        var state = new SyncStateData();
        Baselines.Download(group, group.Files[0], state);
        var vm = await CreateAndInitializeAsync();

        await vm.OpenFoldersCommand.ExecuteAsync();

        Assert.Equal(Path.Combine(_ws.Nas, "UKÁZKA 1", "Working", "Seznam.ods"), _shell.Opened[1]);
    }

    [Fact]
    public async Task ConfirmClose_WithoutOperation_DoesNotAsk()
    {
        var vm = await CreateAndInitializeAsync();

        Assert.True(vm.ConfirmClose());
        Assert.Empty(_dialogs.Confirmations);
    }
}
