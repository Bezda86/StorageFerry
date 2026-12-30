// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.ObjectModel;
using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// View model of the main window: the list of the active files with their check, the block PC and NAS, the log and the
/// settings. Operations with files never overlap – only one runs at a time (<see cref="RunExclusiveAsync"/>, CLAUDE.md
/// rule 7). The buttons of later milestones are inactive and their tooltips name the milestone of docs/plan.md. The
/// synchronization to the NAS is in MainViewModel.Nas.cs, new versions of the application in MainViewModel.Updates.cs.
/// </summary>
public sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    /// <summary>The log in the window keeps at most this many entries (log.txt keeps all).</summary>
    public const int MaxLogEntries = 500;

    /// <summary>At most this many names of unmanaged files in one entry of the log, then "and 3 more".</summary>
    public const int MaxUnmanagedNames = 10;

    private readonly AppVersion _version;
    private readonly AppLanguage _language;
    private readonly AppDataStore _store;
    private readonly AppLog _log;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IUiDispatcher _ui;
    private readonly IDriveLookup _drives;
    private readonly ServerSyncService _server;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The unmanaged files written to the log in this run, by folder – the same list only once (docs/slozky.md).</summary>
    private readonly Dictionary<string, string> _loggedUnmanaged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The old temporary files written to the log in this run, by folder – the same list only once (docs/rozbor_m3.md, 6.2 C).</summary>
    private readonly Dictionary<string, string> _loggedLeftovers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The links in managed folders written to the log in this run – each only once (docs/rozbor_m3b.md, 4.2).</summary>
    private readonly HashSet<string> _loggedLinks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The links and other items that prevent a write and the log has warned about in this run – each only once (docs/rozbor_m4b.md, 3.3).</summary>
    private readonly HashSet<string> _warnedItems = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The items with an invalid name written to the log in this run, by managed folder – the same list only once (docs/bezpecnost.md, finding 6).</summary>
    private readonly Dictionary<Guid, string> _loggedInvalidNames = [];

    /// <summary>The files that are never transferred written to the log in this run, by managed folder – the same list only once (CLAUDE.md, rule 11).</summary>
    private readonly Dictionary<Guid, string> _loggedNotTransferred = [];

    /// <summary>How many files the last known mass change had, by managed folder and side (CLAUDE.md, rule 12).</summary>
    private readonly Dictionary<(Guid Folder, FolderPlace Side), int> _loggedMassChanges = [];

    private AppSettings _settings = new();

    /// <summary>
    /// What the window Settings would refuse in <see cref="_settings"/>: only settings.json that is damaged or was edited by
    /// hand has it. Until it is corrected nothing is downloaded, uploaded or synchronized (docs/bezpecnost.md, finding 9).
    /// </summary>
    private IReadOnlyList<string> _settingsErrors = [];

    private SyncStateData _state = new();

    /// <summary>settings.json and state.json are loaded; before that nothing may be saved over them.</summary>
    private bool _dataLoaded;

    private bool _isBusy;
    private string _busyText = string.Empty;
    private int _progressValue;
    private int _progressMaximum;
    private MainRowViewModel? _selectedRow;

    /// <summary>The running operation saves state.json, also from another thread (download, upload); see <see cref="SaveLogHeight"/>.</summary>
    private bool _operationSavesState;

    /// <param name="version">Version of the application for the bottom bar and the log.</param>
    /// <param name="language">Language the application runs in (saved in the settings, or --lang).</param>
    /// <param name="store">settings.json and state.json in the folder of the data.</param>
    /// <param name="log">Log of events (window and log.txt).</param>
    /// <param name="dialogs">Message boxes and the window Settings.</param>
    /// <param name="shell">Restart of the application, folders in Explorer and the page of the source code.</param>
    /// <param name="ui">Thread of the window for log entries and progress from other threads.</param>
    /// <param name="drives">Drives of Windows for the check of the working folders before the first write (docs/rozbor_m3.md, 10.1).</param>
    /// <param name="server">The check, the download and the upload; the tests give one with their own disk.</param>
    /// <param name="nas">The synchronization to the NAS – one for the whole run, it remembers what the log has shown.</param>
    /// <param name="watcher">The saves on the PC and the time of the next automatic synchronization; the tests give one with their own clock.</param>
    /// <param name="dataFolder">The folder of the data given by --data; null without it (%APPDATA%\StorageFerry).</param>
    /// <param name="updates">New versions of the application; null = this copy cannot be updated.</param>
    public MainViewModel(AppVersion version, AppLanguage language, AppDataStore store, AppLog log, IDialogService dialogs, IShellService shell, IUiDispatcher ui, IDriveLookup drives, ServerSyncService? server = null, NasSyncService? nas = null, ChangeWatcher? watcher = null, string? dataFolder = null, UpdateService? updates = null)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(drives);

        _version = version;
        _language = language;
        _store = store;
        _log = log;
        _dialogs = dialogs;
        _shell = shell;
        _ui = ui;
        _drives = drives;
        _server = server ?? new ServerSyncService();
        _nas = nas ?? new NasSyncService();
        _watcher = watcher ?? new ChangeWatcher();
        _watcher.Elapsed += OnAutoSyncElapsed;
        _watcher.NextChanged += OnNextAutoSyncChanged;
        _watcher.Failed += OnWatchFailed;
        _updates = updates;
        _running = ReleaseList.VersionOf(version.Version);

        Title = dataFolder is null ? Strings.App_Name : TextFormat.Format(Strings.Main_Title_DataFolder, Strings.App_Name, dataFolder);
        VersionText = version.Commit is null
            ? TextFormat.Format(Strings.App_Version, version.Version)
            : TextFormat.Format(Strings.App_VersionWithCommit, version.Version, version.Commit);

        About = new AboutViewModel(version, shell);

        _log.EntryAdded += OnLogEntryAdded;
        OpenSettingsCommand = new AsyncRelayCommand(OpenSettingsAsync, () => !IsBusy);
        CheckServerCommand = new AsyncRelayCommand(() => CheckAsync(withServer: true, waitForTurn: false), () => !IsBusy);
        DownloadCommand = new AsyncRelayCommand(DownloadAsync, () => !IsBusy && Rows.Count > 0);
        UploadCommand = new AsyncRelayCommand(UploadAsync, () => !IsBusy && Rows.Count > 0);
        SyncNasCommand = new AsyncRelayCommand(() => SyncNasAsync(NasSyncTrigger.Manual, waitForTurn: false), () => !IsBusy && SyncsToNas);
        OpenFoldersCommand = new AsyncRelayCommand(OpenFoldersAsync, () => RowForFolders is not null);
        FolderFilesCommand = new RelayCommand(ShowFolderFiles, () => SelectedRow is ManagedFolderRowViewModel);
        UpdateCommand = new AsyncRelayCommand(UpdateAsync, () => ShowsUpdate);
        UpdateCheck = new UpdateCheckViewModel(UpdatesUnavailable, CheckNowAsync);
    }

    /// <summary>
    /// Title of the main window: the name of the application, for a trial with --data also the folder of its data, so the
    /// trial is not taken for the application with the real files.
    /// </summary>
    public string Title { get; }

    /// <summary>Version of the application with the commit it was built from, e.g. "Version 0.1.0 (1a2b3c4)".</summary>
    public string VersionText { get; }

    /// <summary>The block About the application of the window Settings.</summary>
    public AboutViewModel About { get; }

    /// <summary>Tooltip of the button Check server (F5).</summary>
    public string CheckServerToolTip => Strings.Main_CheckServer_ToolTip;

    /// <summary>
    /// Tooltip of the button Open both folders with the name of the folder Working from the settings; with managed
    /// folders a second sentence says what it does for them (docs/rozbor_m3b.md, 5.2).
    /// </summary>
    public string OpenFoldersToolTip
    {
        get
        {
            var text = TextFormat.Format(Strings.Main_OpenFolders_ToolTip, _settings.EffectiveFolderNames.Working.Trim());
            if (ManagedFolders.Count == 0)
                return text;
            return text + " " + (_settings.WorkingFoldersOnNas ? Strings.Main_OpenFolders_ToolTipFolder_OnNas : Strings.Main_OpenFolders_ToolTipFolder);
        }
    }

    /// <summary>Tooltip of the button Download from company with the names of the folders from the settings.</summary>
    public string DownloadToolTip
    {
        get
        {
            var names = _settings.EffectiveFolderNames;
            return TextFormat.Format(Strings.Main_Download_ToolTip, names.Current.Trim(), names.Working.Trim(), names.Backup.Trim());
        }
    }

    /// <summary>Tooltip of the button Upload to company with the name of the folder Backup on the server.</summary>
    public string UploadToolTip => TextFormat.Format(Strings.Main_Upload_ToolTip, _settings.EffectiveFolderNames.ServerBackup.Trim());

    /// <summary>Tooltip of the inactive button Back up.</summary>
    public string BackupToolTip { get; } = AvailableFromMilestone("M6");

    /// <summary>
    /// Rows of the list in the window: the groups in their order, in each group its active files and then its managed
    /// folders (docs/rozbor_m3b.md, 5.2).
    /// </summary>
    public ObservableCollection<MainRowViewModel> Rows { get; } = new();

    /// <summary>Active files of the settings: the groups in their order, in each group its files.</summary>
    public ObservableCollection<FileRowViewModel> Files { get; } = new();

    /// <summary>Managed folders of the settings: the groups in their order, in each group its folders.</summary>
    public ObservableCollection<ManagedFolderRowViewModel> ManagedFolders { get; } = new();

    /// <summary>Log of events, the newest on top.</summary>
    public ObservableCollection<LogEntryViewModel> LogEntries { get; } = new();

    /// <summary>The splitter above the log: the height of the log and its limits (design/vzhled.md, LogSplitter).</summary>
    public LogSplitterViewModel LogSplitter { get; } = new();

    public AsyncRelayCommand OpenSettingsCommand { get; }

    /// <summary>Check server (F5): the server and the working folders, with the time limits (docs/rozbor_m2.md, 4).</summary>
    public AsyncRelayCommand CheckServerCommand { get; }

    /// <summary>Download from company: the window to choose the files, then the download (docs/rozbor_m3.md, 2.1 and 3).</summary>
    public AsyncRelayCommand DownloadCommand { get; }

    /// <summary>Upload to company: the window of the confirmation, then the upload – the only write to the server (rule 1).</summary>
    public AsyncRelayCommand UploadCommand { get; }

    /// <summary>
    /// Open both folders of the selected row (or of the only one): of a file the main folder on the server and Working,
    /// of a managed folder the folder on the server and on the PC.
    /// </summary>
    public AsyncRelayCommand OpenFoldersCommand { get; }

    /// <summary>Folder files…: the window with the files of the selected managed folder (docs/rozbor_m3b.md, 5.3); also a double-click and Enter.</summary>
    public RelayCommand FolderFilesCommand { get; }

    /// <summary>The selected row of the list: a file or a managed folder.</summary>
    public MainRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!SetProperty(ref _selectedRow, value))
                return;

            OnPropertyChanged(nameof(SelectedFile));
            OpenFoldersCommand.RaiseCanExecuteChanged();
            FolderFilesCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The selected row when it is a file.</summary>
    public FileRowViewModel? SelectedFile
    {
        get => SelectedRow as FileRowViewModel;
        set => SelectedRow = value;
    }

    /// <summary>No active file and no managed folder is set up; the main window shows a hint instead.</summary>
    public bool HasNoFiles => _dataLoaded && Rows.Count == 0;

    /// <summary>Header of ServerSection: in the temporary mode the working folders are on the NAS (docs/rozbor_m1c.md, 5).</summary>
    public string ServerSectionHeader => _settings.WorkingFoldersOnNas ? Strings.Main_ServerSection_OnNas : Strings.Main_ServerSection;

    /// <summary>Header of NasSection: PC and NAS, in the temporary mode Temporary mode.</summary>
    public string NasSectionHeader => _settings.WorkingFoldersOnNas ? Strings.Main_NasSection_TemporaryMode : Strings.Main_NasSection;

    /// <summary>Header of the column of versions: Version PC / company, in the temporary mode Version NAS / company.</summary>
    public string VersionsHeader => _settings.WorkingFoldersOnNas ? Strings.Main_FilesGrid_Versions_OnNas : Strings.Main_FilesGrid_Versions;

    /// <summary>Sync now is hidden in the temporary mode: the NAS as a mirror is not used.</summary>
    public bool ShowsSyncButton => !_settings.WorkingFoldersOnNas;

    /// <summary>True while an operation with files runs; the bottom bar then shows its progress.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OpenSettingsCommand.RaiseCanExecuteChanged();
                CheckServerCommand.RaiseCanExecuteChanged();
                DownloadCommand.RaiseCanExecuteChanged();
                UploadCommand.RaiseCanExecuteChanged();
                SyncNasCommand.RaiseCanExecuteChanged();
                UpdateCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(ShowsUpdate));
            }
        }
    }

    /// <summary>What the running operation does, shown next to the progress bar ("Checking the server… 3 of 7").</summary>
    public string BusyText
    {
        get => _busyText;
        private set => SetProperty(ref _busyText, value);
    }

    /// <summary>Number of the file the running operation works on.</summary>
    public int ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    /// <summary>Number of files of the running operation; 0 = the progress bar only moves (saving the settings).</summary>
    public int ProgressMaximum
    {
        get => _progressMaximum;
        private set
        {
            if (SetProperty(ref _progressMaximum, value))
                OnPropertyChanged(nameof(IsProgressIndeterminate));
        }
    }

    public bool IsProgressIndeterminate => ProgressMaximum == 0;

    /// <summary>Current settings (a copy for reading).</summary>
    public AppSettings Settings => _settings.Clone();

    /// <summary>The row whose folders Open both folders opens: the selected one, or the only one in the list.</summary>
    private MainRowViewModel? RowForFolders => SelectedRow ?? (Rows.Count == 1 ? Rows[0] : null);

    /// <summary>
    /// Loads the settings and the state after the main window is shown and checks the working folders – not the server
    /// (reference: RefreshLocalAsync). A damaged settings.json is reported in a dialog and in the log; a damaged state.json
    /// only in the log, as well as settings that can be read but break the rules of the window Settings. Files of version
    /// 0.1.0 are set aside with a warning in the log and no dialog (docs/rozbor_m1b.md, 3.2). A file that cannot be opened
    /// ends the application (<see cref="LoadDataAsync"/>). At the end, while the check runs, the first start of a new
    /// version shows what is new; whether there is a newer one is found out in the background.
    /// </summary>
    public async Task InitializeAsync()
    {
        _log.Info(TextFormat.Format(Strings.Log_AppStarted, VersionText));

        if (await LoadDataAsync() is not { } data)
            return;

        var (settings, state, settingsError, settingsWarning, stateError, stateWarning) = data;
        _settings = settings;
        _settingsErrors = _settings.ValidateLoaded();
        _state = state;

        // Saved only from now on: without the loaded state a move of the splitter would overwrite the baselines in state.json.
        LogSplitter.UserHeight = _state.LogHeight;
        LogSplitter.HeightSet += (_, _) => SaveLogHeight();

        if (settingsError is not null)
        {
            _log.Error(settingsError);
            _dialogs.ShowError(Strings.Settings_Title, settingsError);
        }
        if (settingsWarning is not null)
            _log.Warning(settingsWarning);
        if (stateError is not null)
            _log.Warning(stateError);
        if (stateWarning is not null)
            _log.Warning(stateWarning);

        RebuildRows();
        UpdateNasTexts();

        _log.Info(Rows.Count == 0
            ? Strings.Log_NoFiles
            : ManagedFolders.Count == 0
                ? TextFormat.Format(Strings.Log_FilesLoaded, Files.Count)
                : TextFormat.Format(Strings.Log_FilesAndFoldersLoaded, Files.Count, ManagedFolders.Count));

        foreach (var error in _settingsErrors)
            _log.Error(error);
        if (_settingsErrors.Count > 0)
            _log.Error(Strings.Log_SettingsInvalid);

        _keepsStateFile = stateError is not null;
        var news = CompareWithLastRun();
        await StartAutoSyncAsync();
        var check = Rows.Count > 0 ? CheckAsync(withServer: false, waitForTurn: true) : Task.CompletedTask;
        LastUpdateCheck = LookForUpdateAsync();
        if (news.Count > 0)
            _dialogs.ShowWhatsNew(new WhatsNewViewModel(news));
        await check;
    }

    /// <summary>
    /// settings.json and state.json. Until they are loaded the window is busy, so no button does anything and nothing is
    /// saved over them. When another program holds one of them for several seconds, or a newer StorageFerry saved it, the
    /// user is told and the application ends: with empty data its next save would overwrite the file (docs/rozbor_m4c.md,
    /// 11, answer 7; docs/rozbor_m5.md, 7). The window then stays busy until it closes. Returns null when there is nothing
    /// to go on with.
    /// </summary>
    private async Task<LoadedAppData?> LoadDataAsync()
    {
        IsBusy = true;
        try
        {
            var waiting = new UiProgress<string>(_ui, fileName => BusyText = TextFormat.Format(Strings.Main_Busy_WaitingForFile, fileName));
            var data = await _store.LoadAsync(waiting);

            // The user closed the window meanwhile.
            if (_disposed)
                return null;

            _dataLoaded = true;
            BusyText = string.Empty;
            IsBusy = false;
            return data;
        }
        catch (AppDataUnavailableException ex)
        {
            EndBecause(TextFormat.Format(Strings.AppData_NotReadable, ex.FilePath, ex.Message));
        }
        catch (NewerAppDataException ex)
        {
            EndBecause(TextFormat.Format(Strings.AppData_NewerVersion, ex.FilePath, _version.Version, ReleaseAddress.Page));
        }

        return null;

        // The user closed the window meanwhile: no message appears without it.
        void EndBecause(string message)
        {
            if (_disposed)
                return;

            _log.Error(message);
            _dialogs.ShowError(Strings.App_Name, message);
            _shell.CloseApplication(exitCode: 1);
        }
    }

    /// <summary>
    /// The window asks before it closes while an operation runs (reference: ConfirmClose). Returns false when it has to
    /// stay open. The check only reads; the download and the upload write over temporary files and a rename, so a file
    /// is never left half-written – at most a temporary file stays, which the check reports (docs/rozbor_m3.md, 6.2).
    /// Before the data are loaded no operation can run; an update ends the application by itself.
    /// </summary>
    public bool ConfirmClose() =>
        !IsBusy || !_dataLoaded || _endsForUpdate || _dialogs.Confirm(Strings.App_Name, TextFormat.Format(Strings.Main_CloseDuringOperation, Strings.App_Name));

    public void Dispose()
    {
        if (_disposed)
            return;

        _log.EntryAdded -= OnLogEntryAdded;
        _disposed = true;
        _watcher.Elapsed -= OnAutoSyncElapsed;
        _watcher.NextChanged -= OnNextAutoSyncChanged;
        _watcher.Failed -= OnWatchFailed;
        _watcher.Dispose();
        _closing.Cancel();
        _closing.Dispose();
        _gate.Dispose();
    }

    // ------------------------------------------------------------------ Check

    /// <summary>
    /// The check of the active files and the managed folders (docs/rozbor_m2.md, 4; docs/rozbor_m3b.md, 4): after the
    /// start and after saving the settings only the working folders, with Check server (F5) the server too. It runs off
    /// the thread of the window, writes the results into the rows and into the log, and changes nothing – not even
    /// state.json. The progress counts each managed folder as one item.
    /// </summary>
    private Task CheckAsync(bool withServer, bool waitForTurn)
    {
        var items = CheckItem.ActiveFiles(_settings);
        var folders = FolderCheckItem.ManagedFolders(_settings);
        var count = items.Count + folders.Count;
        var busyText = withServer ? Strings.Main_Busy_CheckingServer : Strings.Main_Busy_CheckingLocal;

        return RunExclusiveAsync(TextFormat.Format(busyText, 0, count), async () =>
        {
            if (count == 0)
            {
                _log.Info(Strings.Log_NoFiles);
                return;
            }

            ProgressMaximum = count;
            var progress = new UiProgress<int>(_ui, number =>
            {
                // A report that arrives after the end of the check changes nothing.
                if (!IsBusy)
                    return;
                ProgressValue = number;
                BusyText = TextFormat.Format(busyText, number, count);
            });

            var state = _state;
            var round = await Task.Run(() => withServer
                ? _server.CheckAsync(items, folders, state, progress)
                : _server.CheckLocalAsync(items, folders, state, progress));

            ApplyResults(round);
            LogRound(round, withServer);
        }, waitForTurn);
    }

    private void ApplyResults(CheckRoundResult round)
    {
        foreach (var result in round.Results)
        {
            var row = Files.FirstOrDefault(r => r.Id == result.File.Id);
            row?.Apply(result, _state.Find(result.File.Id));
        }

        foreach (var result in round.Folders)
        {
            var row = ManagedFolders.FirstOrDefault(r => r.Id == result.Folder.Id);
            row?.Apply(result, _state.FindFolder(result.Folder.Id));
        }
    }

    /// <summary>
    /// Into the log: the roots that did not answer (once each), the links in place of folders (each once per run), the
    /// errors of files and of managed folders, the items skipped in managed folders that prevent a write and the other
    /// links there (each once per run), the unmanaged files (the same list of a folder only once per run) and after Check
    /// server a summary of the statuses.
    /// </summary>
    /// <param name="roots">The roots that did not answer too – not after a download or an upload, whose preparation said it already.</param>
    private void LogRound(CheckRoundResult round, bool withServer, bool roots = true)
    {
        foreach (var root in roots ? round.UnavailableRoots : [])
            _log.Warning(UnavailableRootText(root));

        foreach (var link in round.FolderLinks.Where(link => _warnedItems.Add(link.Path)))
            _log.Warning(TextFormat.Format(Strings.Log_FolderIsLink, link.Name, link.Path));

        // Without its own message the reason of an error is a link, which has its warning.
        foreach (var result in round.Results.Where(r => r.State == FileState.Error && r.ErrorMessage is not null))
            _log.Error(TextFormat.Format(Strings.Log_CheckFailed, result.File.EffectiveName, result.ErrorMessage));

        foreach (var folder in round.Folders)
        {
            var name = folder.Folder.Name.Trim();
            if (folder.State == ManagedFolderState.Error && folder.ErrorMessage is not null)
                _log.Error(TextFormat.Format(Strings.Log_CheckFailed, name, folder.ErrorMessage));

            // A file of the folder that could not be read: the folder keeps its badge, the log says which file and why.
            foreach (var file in folder.Files.Where(f => f.State == FolderFileState.Error && f.ErrorMessage is not null))
                _log.Error(TextFormat.Format(Strings.Log_CheckFailed, $"{name}: {file.RelativePath}", file.ErrorMessage));

            LogSkippedItems(name, folder);
            LogMassChange(name, folder);
        }

        foreach (var folder in round.Unmanaged)
        {
            var names = NamesForLog(folder.Files);
            if (_loggedUnmanaged.TryGetValue(folder.Folder, out var logged) && logged == names)
                continue;

            _loggedUnmanaged[folder.Folder] = names;
            _log.Info(TextFormat.Format(Strings.Log_Unmanaged, folder.Group, folder.FolderName, folder.Files.Count, names));
        }

        LogLeftovers(round.LeftoverTemps);

        if (withServer)
            _log.Info(TextFormat.Format(Strings.Log_CheckServerDone, Summarize(Rows)));
    }

    /// <summary>
    /// The skipped items of a managed folder that are in the way of files of the other side – a warning for the item, not a
    /// line for each file –, the links that prevent nothing, only as an information (docs/rozbor_m4b.md, 3.3), and one
    /// warning each about the items with an invalid name (docs/bezpecnost.md, finding 6) and about the files that are never
    /// transferred (CLAUDE.md, rule 11) – these only when both sides were read, so the list is whole.
    /// </summary>
    private void LogSkippedItems(string name, FolderCheckResult folder)
    {
        foreach (var file in folder.Files)
        {
            if (file.InTheWay is not { } item || !_warnedItems.Add(item.Path))
                continue;

            _log.Warning(folder.Links.Contains(item.Path, StringComparer.OrdinalIgnoreCase)
                ? TextFormat.Format(Strings.Log_FolderLinkSkipped, name, item.Path)
                : TextFormat.Format(Strings.Log_CheckSummaryItem, name, file.Detail));
        }

        foreach (var link in folder.Links.Where(link => !_warnedItems.Contains(link) && _loggedLinks.Add(link)))
            _log.Info(TextFormat.Format(Strings.Log_FolderLinkSkipped, name, link));

        LogNamesOnce(_loggedInvalidNames, folder.InvalidNames, Strings.Log_FolderInvalidNames);
        if (folder.ServerChecked)
            LogNamesOnce(_loggedNotTransferred, folder.NotTransferred, Strings.Log_FolderNotTransferred);

        void LogNamesOnce(Dictionary<Guid, string> logged, IReadOnlyList<string> items, string format)
        {
            var names = NamesForLog(items);
            if (items.Count == 0 || (logged.TryGetValue(folder.Folder.Id, out var last) && last == names))
                return;

            logged[folder.Folder.Id] = names;
            _log.Warning(TextFormat.Format(format, name, items.Count, names));
        }
    }

    /// <summary>
    /// One warning about too many files of a managed folder that changed at once on one side (CLAUDE.md, rule 12), again only
    /// when more of them change or when it happens anew – not after the user transferred a few of them. A folder that was not
    /// compared this time says nothing about it.
    /// </summary>
    private void LogMassChange(string name, FolderCheckResult folder)
    {
        if (folder.ServerChecked)
            LogOnce(FolderPlace.Server, folder.MassChangeOnServer);
        if (folder.ServerChecked || folder.State is ManagedFolderState.NotChecked or ManagedFolderState.ModifiedNotChecked)
            LogOnce(_settings.WorkingFoldersOnNas ? FolderPlace.Nas : FolderPlace.Pc, folder.MassChangeOnPc);

        void LogOnce(FolderPlace place, MassChange? change)
        {
            var side = (folder.Folder.Id, place);
            if (change is null)
            {
                _loggedMassChanges.Remove(side);
                return;
            }

            var isMore = !_loggedMassChanges.TryGetValue(side, out var last) || change.Changed > last;
            _loggedMassChanges[side] = change.Changed;
            if (isMore)
                _log.Warning(TextFormat.Format(Strings.Log_FolderMassChange, name, FolderTexts.Place(place), change.Changed, change.Known));
        }
    }

    /// <summary>
    /// Old temporary files of an interrupted download, upload or synchronization: reported once per run, never deleted
    /// (docs/rozbor_m3.md, 6.2 C).
    /// </summary>
    private void LogLeftovers(IEnumerable<LeftoverFolder> folders)
    {
        foreach (var folder in folders)
        {
            var names = NamesForLog(folder.Files);
            if (_loggedLeftovers.TryGetValue(folder.Folder, out var logged) && logged == names)
                continue;

            _loggedLeftovers[folder.Folder] = names;
            _log.Warning(TextFormat.Format(Strings.Log_TempLeftover, folder.Folder, names, Strings.App_Name));
        }
    }

    /// <summary>At most <see cref="MaxUnmanagedNames"/> names, then "and 3 more".</summary>
    private static string NamesForLog(IReadOnlyList<string> files)
    {
        var names = string.Join(", ", files.Take(MaxUnmanagedNames));
        if (files.Count > MaxUnmanagedNames)
            names += " " + TextFormat.Format(Strings.Log_Unmanaged_More, files.Count - MaxUnmanagedNames);
        return names;
    }

    // ------------------------------------------------------------------ Download and upload

    /// <summary>
    /// With errors in the settings a download or an upload does not even start its preparation, and the log says why. The
    /// services check it again right before the first write, <see cref="NasSyncService"/> before it compares anything.
    /// </summary>
    private bool SettingsAllowOperation()
    {
        foreach (var error in _settingsErrors)
            _log.Error(TextFormat.Format(Strings.Log_OperationNotStarted, error));
        return _settingsErrors.Count == 0;
    }

    /// <summary>
    /// Download from company (docs/rozbor_m3.md, 2.1, 2.3 and 3; docs/rozbor_m3b.md, 6): the preparation reads like F5,
    /// the window shows every file checked by its status and the managed folders after them, one question comes when the
    /// checked files overwrite working copies with changes and one for each managed folder with a mass change, then the
    /// download off the thread of the window and a check of the server, so the statuses are right again. Nothing is ever
    /// written to the server. After it comes the synchronization to the NAS as another operation (docs/rozbor_m4.md, 3.3).
    /// </summary>
    private async Task DownloadAsync()
    {
        if (!SettingsAllowOperation())
            return;

        var items = CheckItem.ActiveFiles(_settings);
        var folders = FolderCheckItem.ManagedFolders(_settings);
        var count = items.Count + folders.Count;
        var done = false;
        await RunExclusiveAsync(TextFormat.Format(Strings.Main_Busy_PreparingDownload, 0, count), async () =>
        {
            if (count == 0)
            {
                _log.Info(Strings.Log_NoFiles);
                return;
            }

            var state = _state;
            var settings = _settings;
            ProgressMaximum = count;
            var preparing = CountProgress(Strings.Main_Busy_PreparingDownload, count);
            var plan = await Task.Run(() => _server.PlanDownloadAsync(items, folders, state, preparing));
            ApplyResults(plan.Round);
            LogRound(plan.Round, withServer: false);

            var names = settings.EffectiveFolderNames;
            var window = new DownloadViewModel(plan.Items, plan.Folders, names, settings.WorkingFoldersOnNas);
            if (!_dialogs.ChooseDownload(window) || window.Result is not { } result || (result.Count == 0 && window.FolderResult.Count == 0))
            {
                _log.Info(Strings.Log_Download_Cancelled);
                return;
            }

            var chosen = result.ToList();
            var overwriting = chosen.Where(item => item.OverwritesChanges).ToList();
            if (overwriting.Count > 0)
            {
                var question = TextFormat.Format(Strings.Download_OverwriteQuestion, string.Join(", ", overwriting.Select(item => item.Item.File.EffectiveName)), names.Backup.Trim());
                if (!_dialogs.Confirm(Strings.Download_Title, question))
                {
                    foreach (var item in overwriting)
                        _log.Info(TextFormat.Format(Strings.Log_Download_Kept, item.Item.File.EffectiveName));
                    chosen.RemoveAll(item => item.OverwritesChanges);
                }
            }

            var chosenFolders = window.FolderResult.Select(ConfirmMassChange).Where(folder => folder.Files.Count > 0).ToList();
            if (chosen.Count > 0 || chosenFolders.Count > 0)
            {
                var total = chosen.Count + chosenFolders.Sum(folder => folder.Files.Count(file => file.Action != FolderDownloadAction.Blocked));
                var progress = StartOperation(Strings.Main_Busy_Downloading, Strings.Main_DownloadingFolder, total);
                var summary = await Task.Run(() => _server.ExecuteDownloadAsync(chosen, chosenFolders, state, settings, _drives, _log, SaveState, progress));
                done = !summary.NotStarted;
                if (done)
                    _log.Add(summary.Level, TextFormat.Format(Strings.Log_DownloadDone, summary.Text));
            }

            await RefreshAsync(items, state);
        }, waitForTurn: false, savesState: true);

        if (done)
            await SyncNasAsync(NasSyncTrigger.AfterOperation, waitForTurn: true);
    }

    /// <summary>
    /// Upload to company (docs/rozbor_m3.md, 2.2 and 4): the preparation reads like F5; without changes only a message,
    /// otherwise the window of the confirmation with both writes to the server; after Upload selected one more question for
    /// each managed folder with a mass change and the upload – the only code that writes to the server (CLAUDE.md, rule 1) –
    /// off the thread of the window, then a check of the server and the synchronization to the NAS as another operation
    /// (docs/rozbor_m4.md, 3.3).
    /// </summary>
    private async Task UploadAsync()
    {
        if (!SettingsAllowOperation())
            return;

        var items = CheckItem.ActiveFiles(_settings);
        var folders = FolderCheckItem.ManagedFolders(_settings);
        var count = items.Count + folders.Count;
        var done = false;
        await RunExclusiveAsync(TextFormat.Format(Strings.Main_Busy_PreparingUpload, 0, count), async () =>
        {
            if (count == 0)
            {
                _log.Info(Strings.Log_NoFiles);
                return;
            }

            var state = _state;
            var settings = _settings;
            ProgressMaximum = count;
            var preparing = CountProgress(Strings.Main_Busy_PreparingUpload, count);
            var plan = await Task.Run(() => _server.PrepareUploadAsync(items, folders, state, preparing));
            ApplyResults(plan.Round);
            LogRound(plan.Round, withServer: false);

            if (plan.IsEmpty)
            {
                _log.Info(Strings.Main_NothingToUpload);
                _dialogs.ShowInfo(Strings.Upload_Title, Strings.Main_NothingToUpload);
                return;
            }

            var window = new UploadConfirmViewModel(plan.Items, plan.Folders, settings.EffectiveFolderNames, settings.WorkingFoldersOnNas);
            if (!_dialogs.ConfirmUpload(window) || window.Result is not { } chosen || (chosen.Count == 0 && window.FolderResult.Count == 0))
            {
                _log.Info(Strings.Log_Upload_Cancelled);
                return;
            }

            // The baselines alone are no reason for an upload, as in the window.
            var chosenFolders = window.FolderResult.Select(ConfirmMassChange).Where(folder => folder.Files.Any(file => file.Action != FolderUploadAction.Baseline)).ToList();
            if (chosen.Count > 0 || chosenFolders.Count > 0)
            {
                var total = chosen.Count + chosenFolders.Sum(folder => folder.Files.Count(file => file.Action != FolderUploadAction.Blocked));
                var progress = StartOperation(Strings.Main_Busy_Uploading, Strings.Main_UploadingFolder, total);
                var summary = await Task.Run(() => _server.ExecuteUploadAsync(chosen, chosenFolders, plan.PreparedAtUtc, state, settings, _drives, _log, SaveState, progress));
                done = !summary.NotStarted;
                if (done)
                    _log.Add(summary.Level, TextFormat.Format(Strings.Log_UploadDone, summary.Text));
            }

            await RefreshAsync(items, state);
        }, waitForTurn: false, savesState: true);

        if (done)
            await SyncNasAsync(NasSyncTrigger.AfterOperation, waitForTurn: true);
    }

    /// <summary>The chosen files of a folder after the question about a mass change; without one as they are.</summary>
    private FolderDownloadChoice ConfirmMassChange(FolderDownloadChoice choice)
    {
        var item = choice.Folder.Item;
        if (choice.MassChange is not { } change)
            return choice;
        return ConfirmMassChange(Strings.Download_Title, item.Name, change, item.PcFolder) ? choice with { MassChangeConfirmed = true } : choice.WithoutChanged();
    }

    /// <summary>The same for the upload.</summary>
    private FolderUploadChoice ConfirmMassChange(FolderUploadChoice choice)
    {
        var item = choice.Folder.Item;
        if (choice.MassChange is not { } change)
            return choice;
        return ConfirmMassChange(Strings.Upload_Title, item.Name, change, item.ServerFolder) ? choice with { MassChangeConfirmed = true } : choice.WithoutChanged();
    }

    /// <summary>
    /// So many files of one managed folder are about to be overwritten at once (CLAUDE.md, rule 12): the default answer is
    /// No, and No leaves out only the changed files of this folder.
    /// </summary>
    private bool ConfirmMassChange(string title, string folderName, MassChange change, string? target)
    {
        if (_dialogs.Confirm(title, MassChangeTexts.Question(folderName, change, target)))
            return true;

        _log.Info(TextFormat.Format(Strings.Log_MassChangeNotConfirmed, folderName, change.Changed));
        return false;
    }

    /// <summary>After a download or an upload: a check of the server, so the rows show the new statuses (reference).</summary>
    private async Task RefreshAsync(IReadOnlyList<CheckItem> items, SyncStateData state)
    {
        var folders = FolderCheckItem.ManagedFolders(_settings);
        var count = items.Count + folders.Count;
        ProgressValue = 0;
        ProgressMaximum = count;
        BusyText = TextFormat.Format(Strings.Main_Busy_CheckingServer, 0, count);
        var checking = CountProgress(Strings.Main_Busy_CheckingServer, count);
        var round = await Task.Run(() => _server.CheckAsync(items, folders, state, checking));
        ApplyResults(round);
        LogRound(round, withServer: false, roots: false);
    }

    /// <summary>"Preparing the download… 3 of 7" from the thread pool to the bottom bar.</summary>
    private UiProgress<int> CountProgress(string format, int count) =>
        new(_ui, number =>
        {
            if (!IsBusy)
                return;
            ProgressValue = number;
            BusyText = TextFormat.Format(format, number, count);
        });

    /// <summary>
    /// The bottom bar for the download or the upload: "Uploading… 1 of 2", in a managed folder "Downloading… Originals 35 of
    /// 120" (docs/rozbor_m3b.md, 10), or the check right before the write.
    /// </summary>
    private UiProgress<OperationProgress> StartOperation(string format, string folderFormat, int count)
    {
        ProgressValue = 0;
        ProgressMaximum = count;
        BusyText = TextFormat.Format(format, 0, count);
        return new UiProgress<OperationProgress>(_ui, progress =>
        {
            if (!IsBusy)
                return;
            ProgressValue = progress.Number;
            BusyText = (progress.Phase, progress.Folder) switch
            {
                (OperationPhase.FinalCheck, null) => Strings.Main_Busy_FinalCheck,
                (OperationPhase.FinalCheck, { } folder) => TextFormat.Format(Strings.Main_FinalCheckFolder, folder, progress.Number, count),
                (_, null) => TextFormat.Format(format, progress.Number, count),
                (_, { } folder) => TextFormat.Format(folderFormat, folder, progress.Number, count),
            };
        });
    }

    private string UnavailableRootText(UnavailableRoot root)
    {
        if (root.StoppedAnswering)
            return TextFormat.Format(Strings.Check_StoppedAnswering, root.Root, ServerSyncService.Seconds(_server.ReadTimeout));

        var seconds = ServerSyncService.Seconds(_server.ProbeTimeout);
        if (root.Place == RootPlace.Server)
            return TextFormat.Format(Strings.Log_ServerUnavailable, root.Root, seconds);

        return TextFormat.Format(_settings.WorkingFoldersOnNas ? Strings.Check_WorkingFoldersUnavailable_Nas : Strings.Check_WorkingFoldersUnavailable_Disk, root.Root, seconds);
    }

    /// <summary>
    /// "Unchanged: 3, Ready to upload: 1" – the most frequent status first (reference: Summarize, without lower case); a
    /// managed folder counts as one row with its summary badge.
    /// </summary>
    internal static string Summarize(IEnumerable<MainRowViewModel> rows) =>
        string.Join(", ", rows
            .GroupBy(row => row.StatusText)
            .OrderByDescending(group => group.Count())
            .Select(group => TextFormat.Format(Strings.Log_CheckSummaryItem, group.Key, group.Count())));

    // ------------------------------------------------------------------ Open both folders

    /// <summary>
    /// Opens in Explorer the main folder on the server and the folder Working of the file (in the temporary mode on the
    /// NAS), each with the file selected when it is there; of a managed folder the folder on the server and on the PC.
    /// Each folder is checked with the time limit first; a missing or unavailable folder only goes to the log, nothing is
    /// created. Not an operation with files: it may run any time.
    /// </summary>
    private async Task OpenFoldersAsync()
    {
        switch (RowForFolders)
        {
            case FileRowViewModel file:
                await OpenFoldersOfFileAsync(file);
                break;
            case ManagedFolderRowViewModel folder:
                await OpenManagedFolderAsync(folder, FolderPlace.Server, relativePath: null);
                await OpenManagedFolderAsync(folder, FolderPlace.Pc, relativePath: null);
                break;
        }
    }

    private async Task OpenFoldersOfFileAsync(FileRowViewModel row)
    {
        var item = new CheckItem(row.Group, row.File, _settings.EffectiveFolderNames, _settings.WorkingFoldersOnNas);
        if (!item.HasValidPaths)
        {
            _log.Warning(Strings.Check_FoldersInvalid);
            return;
        }

        await OpenFolderAsync(item.ServerFolder!, item.ServerFile!, () => _log.Warning(TextFormat.Format(Strings.Check_ServerMainFolderMissing, item.ServerFolder)));
        await OpenFolderAsync(item.WorkingFolder!, item.WorkingFile!, () => _log.Info(TextFormat.Format(Strings.Check_FolderNotCreatedYet, item.WorkingFolder)));
    }

    private async Task OpenFolderAsync(string folder, string file, Action whenMissing)
    {
        var (state, fileExists) = await _server.ProbeForOpeningAsync(folder, file);
        switch (state)
        {
            case DirectoryState.Exists when fileExists:
                _shell.SelectFile(file);
                break;
            case DirectoryState.Exists:
                _shell.OpenFolder(folder);
                break;
            case DirectoryState.Missing:
                whenMissing();
                break;
            default:
                _log.Warning(TextFormat.Format(Strings.Log_FolderUnavailable, folder, ServerSyncService.Seconds(_server.ProbeTimeout)));
                break;
        }
    }

    /// <summary>
    /// Opens a managed folder on the server or on the PC (in the temporary mode on the NAS) in Explorer, with the file of
    /// the relative path selected when it is there (window Folder files). Both are checked with the time limits first; a
    /// missing or unavailable folder only goes to the log, nothing is created (docs/rozbor_m3b.md, 5.2 and 5.3).
    /// </summary>
    private async Task OpenManagedFolderAsync(ManagedFolderRowViewModel row, FolderPlace place, string? relativePath)
    {
        var item = row.Item;
        if (!item.HasValidPaths)
        {
            _log.Warning(Strings.Check_FoldersInvalid);
            return;
        }

        var folder = place == FolderPlace.Server ? item.ServerFolder! : item.PcFolder!;
        if (relativePath is not null)
        {
            var file = Path.Combine(folder, relativePath);
            var (state, fileExists) = await _server.ProbeForOpeningAsync(Path.GetDirectoryName(file) ?? folder, file);
            if (state == DirectoryState.Exists && fileExists)
            {
                _shell.SelectFile(file);
                return;
            }
        }

        switch (await _server.ProbeFolderForOpeningAsync(folder))
        {
            case DirectoryState.Exists:
                _shell.OpenFolder(folder);
                break;
            case DirectoryState.Missing when place == FolderPlace.Server:
                _log.Warning(TextFormat.Format(Strings.Check_ManagedFolderMissing, item.Name));
                break;
            case DirectoryState.Missing:
                _log.Info(TextFormat.Format(Strings.Check_FolderNotCreatedYet, folder));
                break;
            default:
                _log.Warning(TextFormat.Format(Strings.Log_FolderUnavailable, folder, ServerSyncService.Seconds(_server.ProbeTimeout)));
                break;
        }
    }

    // ------------------------------------------------------------------ Folder files

    /// <summary>
    /// The window Folder files of the selected managed folder (docs/rozbor_m3b.md, 5.3): only for reading, with the result
    /// of the last check; F5 in the window checks the server and the window shows the new result.
    /// </summary>
    private void ShowFolderFiles()
    {
        if (SelectedRow is not ManagedFolderRowViewModel row)
            return;

        using var window = new ManagedFolderViewModel(row, (place, relativePath) => OpenManagedFolderAsync(row, place, relativePath), CheckServerCommand);
        _dialogs.ShowFolderFiles(window);
    }

    // ------------------------------------------------------------------ Settings

    /// <summary>
    /// Opens the window Settings and saves what it returns. When the save fails, the window opens again with the
    /// unsaved values and the error, so nothing the user wrote is lost (a change against the reference).
    /// After a save with another language it offers a restart; otherwise the working folders are checked again.
    /// </summary>
    private async Task OpenSettingsAsync()
    {
        var savedLanguage = AppLanguage.FromCode(_settings.Language) ?? AppLanguage.Default;
        var values = _settings.Clone();
        string? error = null;

        while (true)
        {
            var edited = _dialogs.EditSettings(values, error, UpdateCheck, About);
            if (edited is null)
                return;

            error = await SaveSettingsAsync(edited);
            if (error is null)
            {
                if (!OfferRestartForLanguage(savedLanguage, AppLanguage.FromCode(edited.Language) ?? AppLanguage.Default) && Rows.Count > 0)
                    await CheckAsync(withServer: false, waitForTurn: true);
                return;
            }

            values = edited;
        }
    }

    /// <summary>
    /// The language applies after a restart. The question comes only when the saved language changed and differs from
    /// the language the application runs in (which may come from --lang). Returns true when the restart was started.
    /// </summary>
    private bool OfferRestartForLanguage(AppLanguage before, AppLanguage after)
    {
        if (after == before || after == _language)
            return false;

        if (!_dialogs.Confirm(Strings.App_Name, TextFormat.Format(Strings.Main_RestartForLanguage, Strings.App_Name)))
            return false;

        _shell.RestartApplication();
        return true;
    }

    /// <summary>Saves the settings and applies them; returns the error, or null when they were saved.</summary>
    private async Task<string?> SaveSettingsAsync(AppSettings edited)
    {
        string? error = null;

        await RunExclusiveAsync(Strings.Main_Busy_SavingSettings, async () =>
        {
            try
            {
                _store.SaveSettings(edited);
            }
            catch (Exception ex)
            {
                // Whatever the reason, the window Settings opens again with the values, so catch everything here.
                error = TextFormat.Format(Strings.Settings_SaveFailed, ex.Message);
                _log.Error(error);
                return;
            }

            ResetStateOfMovedFiles(_settings, edited);
            ResetStateOfMovedFolders(_settings, edited);
            _settings = edited;
            _settingsErrors = edited.ValidateLoaded();
            _state.RemoveUnknown(SyncStateData.KnownIds(_settings));

            RebuildRows();
            UpdateNasTexts();
            _log.Success(Strings.Log_SettingsSaved);
            await StartAutoSyncAsync();
        }, waitForTurn: true, savesState: true);

        return error;
    }

    /// <summary>
    /// When the path of a file on the server or in Working on the PC changes – the main folder or the root folder on the
    /// PC of its group, its file name or the name of the folder Working – its old baseline is no longer valid and the
    /// file has to be downloaded again (reference: ResetStateOfMovedFiles). A change on the NAS keeps the baseline.
    /// </summary>
    private void ResetStateOfMovedFiles(AppSettings previous, AppSettings current)
    {
        var before = PathsOfFiles(previous);
        foreach (var (file, now) in PathsOfFiles(current).Values)
        {
            if (!before.TryGetValue(file.Id, out var old))
                continue;

            var moved = !SamePath(old.Paths.Server, now.Server) || !SamePath(old.Paths.Working, now.Working);
            if (moved && _state.Files.Remove(file.Id))
                _log.Info(TextFormat.Format(Strings.Log_PathChanged, file.EffectiveName));
        }
    }

    /// <summary>The file on the server and in Working on the PC, for each file of the settings.</summary>
    private static Dictionary<Guid, (TrackedFile File, (string? Server, string? Working) Paths)> PathsOfFiles(AppSettings settings)
    {
        var paths = new Dictionary<Guid, (TrackedFile, (string?, string?))>();
        foreach (var group in settings.Groups)
        {
            var folders = settings.FoldersOf(group);
            foreach (var file in group.Files)
                paths[file.Id] = (file, (folders.ServerFile(file.FileName), folders.PcWorkingFile(file.FileName)));
        }
        return paths;
    }

    /// <summary>
    /// The same for the managed folders (docs/rozbor_m3b.md, 3.5): when the path of a folder on the server or on the PC
    /// changes – the main folder or the root folder on the PC of its group (also in the temporary mode) or its name – the
    /// baselines of its files are dropped and the next check compares the files as without a baseline (4.5). A change on
    /// the NAS keeps them.
    /// </summary>
    private void ResetStateOfMovedFolders(AppSettings previous, AppSettings current)
    {
        var before = PathsOfFolders(previous);
        foreach (var (folder, now) in PathsOfFolders(current).Values)
        {
            if (!before.TryGetValue(folder.Id, out var old))
                continue;

            var moved = !SamePath(old.Paths.Server, now.Server) || !SamePath(old.Paths.Pc, now.Pc);
            if (moved && _state.Folders.Remove(folder.Id))
                _log.Info(TextFormat.Format(Strings.Log_FolderPathChanged, folder.Name));
        }
    }

    /// <summary>The managed folder on the server and on the PC (in the temporary mode on the NAS), for each managed folder.</summary>
    private static Dictionary<Guid, (ManagedFolder Folder, (string? Server, string? Pc) Paths)> PathsOfFolders(AppSettings settings)
    {
        var paths = new Dictionary<Guid, (ManagedFolder, (string?, string?))>();
        foreach (var group in settings.Groups)
        {
            var folders = settings.FoldersOf(group);
            foreach (var folder in group.ManagedFolders)
                paths[folder.Id] = (folder, (folders.ManagedFolderPath(FolderPlace.Server, folder.Name), folders.ManagedFolderPath(FolderPlace.Pc, folder.Name)));
        }
        return paths;
    }

    private static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ Helpers

    /// <summary>
    /// Runs one operation with files at a time (CLAUDE.md, rule 7) with its progress in the bottom bar. The check after
    /// the start and after saving the settings waits for its turn; a button does not wait and says so in the log
    /// (reference). state.json is saved only after an operation that changed it – the check never does. That save also
    /// takes the height of the log set meanwhile (<see cref="SaveLogHeight"/>). What waited for its turn during an update
    /// does not start any more: Update.exe already waits for the end of the application.
    /// </summary>
    private async Task RunExclusiveAsync(string busyText, Func<Task> action, bool waitForTurn, bool savesState = false)
    {
        if (waitForTurn)
        {
            await _gate.WaitAsync();
        }
        else if (!await _gate.WaitAsync(0))
        {
            _log.Warning(Strings.Log_OperationRunning);
            return;
        }

        if (_endsForUpdate)
        {
            _gate.Release();
            return;
        }

        IsBusy = true;
        BusyText = busyText;
        _operationSavesState = savesState;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            // An operation must never take the application down; the user sees the error in the log.
            _log.Unexpected(ex);
        }
        finally
        {
            _operationSavesState = false;
            if (savesState)
            {
                _state.LogHeight = LogSplitter.UserHeight;
                SaveState();
            }
            IsBusy = false;
            BusyText = string.Empty;
            ProgressMaximum = 0;
            ProgressValue = 0;

            // When the window has closed meanwhile, nothing waits for a turn any more.
            if (!_disposed)
                _gate.Release();
        }
    }

    /// <summary>The rows from the settings: in each group its active files, then its managed folders (docs/rozbor_m3b.md, 5.2).</summary>
    private void RebuildRows()
    {
        var names = _settings.EffectiveFolderNames;
        var onNas = _settings.WorkingFoldersOnNas;
        SelectedRow = null;
        Rows.Clear();
        Files.Clear();
        ManagedFolders.Clear();

        foreach (var group in _settings.Groups)
        {
            foreach (var file in group.Files.Where(f => f.IsActive))
            {
                var row = new FileRowViewModel(group, file, names, onNas, _state.Find(file.Id));
                Files.Add(row);
                Rows.Add(row);
            }

            foreach (var folder in group.ManagedFolders)
            {
                var row = new ManagedFolderRowViewModel(group, folder, names, onNas, _state.FindFolder(folder.Id));
                ManagedFolders.Add(row);
                Rows.Add(row);
            }
        }

        OnPropertyChanged(nameof(HasNoFiles));
        OnPropertyChanged(nameof(OpenFoldersToolTip));
        OnPropertyChanged(nameof(DownloadToolTip));
        OnPropertyChanged(nameof(UploadToolTip));
        OpenFoldersCommand.RaiseCanExecuteChanged();
        FolderFilesCommand.RaiseCanExecuteChanged();
        DownloadCommand.RaiseCanExecuteChanged();
        UploadCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Saves the height of the log when the splitter is let go or double-clicked. During a download or an upload, which
    /// saves state.json from another thread, the state and the file stay alone and the last save of the operation takes the
    /// height (<see cref="RunExclusiveAsync"/>). The check only reads the state and never saves it, so it does not matter.
    /// </summary>
    private void SaveLogHeight()
    {
        if (_operationSavesState || _state.LogHeight == LogSplitter.UserHeight)
            return;

        _state.LogHeight = LogSplitter.UserHeight;
        SaveState();
    }

    private void SaveState()
    {
        try
        {
            _store.SaveState(_state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error(TextFormat.Format(Strings.Log_StateSaveFailed, ex.Message));
        }
    }

    private void OnLogEntryAdded(object? sender, LogEntry entry) =>
        _ui.Post(() =>
        {
            LogEntries.Insert(0, new LogEntryViewModel(entry));
            while (LogEntries.Count > MaxLogEntries)
                LogEntries.RemoveAt(LogEntries.Count - 1);
        });

    private static string AvailableFromMilestone(string milestone) =>
        TextFormat.Format(Strings.Main_AvailableFromMilestone, milestone);

    /// <summary>Progress of an operation reported from the thread pool and shown on the thread of the window.</summary>
    private sealed class UiProgress<T>(IUiDispatcher ui, Action<T> show) : IProgress<T>
    {
        public void Report(T value) => ui.Post(() => show(value));
    }
}
