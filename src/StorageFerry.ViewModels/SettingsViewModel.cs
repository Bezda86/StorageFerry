// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>What the window Settings needs from outside; the tests give fakes.</summary>
public sealed class SettingsServices
{
    /// <summary>Dialogs of Windows for files and folders.</summary>
    public required IPickerService Picker { get; init; }

    /// <summary>The question before a group with files is removed.</summary>
    public required IDialogService Dialogs { get; init; }

    /// <summary>Thread of the window, to which the results of the checks of folders come back.</summary>
    public required IUiDispatcher Ui { get; init; }

    /// <summary>A new round of checks of folders for each check of the overview (the root of a path is checked once per round).</summary>
    public Func<IDirectoryProbe> NewProbeRound { get; init; } = () => new ReachabilityCache(ReachabilityCache.DefaultTimeout);

    /// <summary>
    /// What Windows knows about the drive letters (type, UNC path of a network drive) for the checks of the root folder
    /// on the PC: not on the network, in the temporary mode not on the server of a main folder (docs/rozbor_m1c.md, 3).
    /// </summary>
    public required IDriveLookup Drives { get; init; }

    /// <summary>The folder of the application, in which no root folder may lie (docs/rozbor_m5.md, 2.4).</summary>
    public ProgramFolder ProgramFolder { get; init; } = ProgramFolder.NotPackaged;

    /// <summary>Check now for a new version, or why the application cannot be updated.</summary>
    public UpdateCheckViewModel Updates { get; init; } = new(Strings.Update_NotPackaged, () => Task.FromResult((string.Empty, false)));

    /// <summary>Version, license and source code of the application.</summary>
    public required AboutViewModel About { get; init; }

    /// <summary>Pause after typing a root folder or a folder name before the folders are checked again.</summary>
    public TimeSpan RefreshDelay { get; init; } = TimeSpan.FromMilliseconds(500);
}

/// <summary>
/// Window Settings (docs/rozbor_m1b.md, 5): the folder groups with the overview of their folders, the managed files and
/// the managed folders (docs/rozbor_m3b.md, 3.2) of the selected group, the folder names, the synchronization, the
/// language, the updates and what the application is. Nothing is saved here – Save checks the values and hands them over as <see cref="Result"/>; nothing is
/// created on the disk or the network either.
/// </summary>
public sealed class SettingsViewModel : ViewModelBase, IDisposable
{
    private readonly SettingsServices _services;
    private readonly AppSettings _original;

    private FolderGroupViewModel? _selectedGroup;
    private TrackedFileRowViewModel? _selectedFile;
    private ManagedFolderSettingsRow? _selectedManagedFolder;
    private string _folderNameServerBackup;
    private string _folderNameCurrent;
    private string _folderNameWorking;
    private string _folderNameBackup;
    private string _folderNameArchive;
    private bool _folderNamesFollowLanguage;
    private bool _autoSyncToNas;
    private bool _workingFoldersOnNas;
    private string _autoSyncDelayText;
    private AppLanguage _language;
    private bool _checkForUpdates;
    private string _errorText;

    /// <param name="settings">Values to show; the object itself is not changed.</param>
    /// <param name="services">Dialogs, the thread of the window and the checks of folders.</param>
    /// <param name="settingsFilePath">Path of settings.json, shown in the footer.</param>
    /// <param name="error">Error of a save that failed; the window opens again with it.</param>
    public SettingsViewModel(AppSettings settings, SettingsServices services, string settingsFilePath, string? error = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(settingsFilePath);

        _services = services;
        _original = settings;
        SettingsFilePath = settingsFilePath;
        SavedToText = TextFormat.Format(Strings.Settings_SavedTo, settingsFilePath);

        _language = settings.LanguageOrDefault;
        Languages = AppLanguage.All
            .Select(language => new LanguageOptionViewModel(language, NameOf(language), language == _language, OnLanguageSelected))
            .ToList();

        // Until the first save the default names follow the language chosen below, unless the user changes one of them.
        _folderNamesFollowLanguage = settings.FolderNames is null;
        var names = settings.FolderNames ?? FolderNames.Defaults(_language);
        _folderNameServerBackup = names.ServerBackup;
        _folderNameCurrent = names.Current;
        _folderNameWorking = names.Working;
        _folderNameBackup = names.Backup;
        _folderNameArchive = names.Archive;

        _autoSyncToNas = settings.AutoSyncToNas;
        _workingFoldersOnNas = settings.WorkingFoldersOnNas;
        _checkForUpdates = settings.CheckForUpdates;
        _autoSyncDelayText = settings.AutoSyncDelayMinutes.ToString(CultureInfo.InvariantCulture);
        _errorText = error ?? string.Empty;

        Overview = new FolderOverviewViewModel(services, _workingFoldersOnNas);
        ManagedFolderOverview = new ManagedFolderOverviewViewModel(services, _workingFoldersOnNas);
        Groups = new ObservableCollection<FolderGroupViewModel>();
        foreach (var group in settings.Groups)
            Groups.Add(Attach(new FolderGroupViewModel(group)));

        AddGroupCommand = new RelayCommand(AddGroup);
        RemoveGroupCommand = new RelayCommand(RemoveGroup, () => SelectedGroup is not null);
        BrowseServerRootCommand = new RelayCommand(BrowseServerRoot, () => SelectedGroup is not null);
        BrowsePcRootCommand = new RelayCommand(() => BrowseRoot(FolderPlace.Pc), () => SelectedGroup is not null);
        BrowseNasRootCommand = new RelayCommand(() => BrowseRoot(FolderPlace.Nas), () => SelectedGroup is not null);
        CheckFoldersCommand = new RelayCommand(Overview.Refresh, () => SelectedGroup is not null);
        AddFromServerCommand = new RelayCommand(AddFromServer, () => SelectedGroup is not null);
        AddEmptyCommand = new RelayCommand(AddEmpty, () => SelectedGroup is not null);
        RemoveCommand = new RelayCommand(Remove, () => SelectedFile is not null);
        AddManagedFolderCommand = new RelayCommand(AddManagedFolder, () => SelectedGroup is not null);
        AddEmptyManagedFolderCommand = new RelayCommand(AddEmptyManagedFolder, () => SelectedGroup is not null);
        RemoveManagedFolderCommand = new RelayCommand(RemoveManagedFolder, () => SelectedManagedFolder is not null);
        CheckManagedFolderCommand = new RelayCommand(ManagedFolderOverview.Refresh, () => SelectedManagedFolder is not null);
        SaveCommand = new RelayCommand(Save);
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, false));

        SelectedGroup = Groups.FirstOrDefault();
        if (SelectedGroup is null)
            UpdateOverview(immediately: true);
    }

    /// <summary>The window should close: true = with <see cref="Result"/>, false = cancelled.</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>A group was added; the window starts editing its name.</summary>
    public event EventHandler<FolderGroupViewModel>? GroupAdded;

    /// <summary>An empty row of a file was added; the window starts editing its file name.</summary>
    public event EventHandler<TrackedFileRowViewModel>? EmptyFileAdded;

    public string SettingsFilePath { get; }

    /// <summary>"Settings are saved to: …" in the footer.</summary>
    public string SavedToText { get; }

    // ---------- Folder groups ----------

    public ObservableCollection<FolderGroupViewModel> Groups { get; }

    /// <summary>The group shown on the tabs Folder groups and Managed files (one selection for both).</summary>
    public FolderGroupViewModel? SelectedGroup
    {
        get => _selectedGroup;
        set
        {
            if (!SetProperty(ref _selectedGroup, value))
                return;

            SelectedFile = null;
            SetSelectedManagedFolder(value?.ManagedFolders.FirstOrDefault(), updateOverview: false);
            OnPropertyChanged(nameof(HasSelectedGroup));
            OnPropertyChanged(nameof(HasNoGroupSelected));
            OnPropertyChanged(nameof(GroupFoldersHeader));
            OnPropertyChanged(nameof(TrackedFilesHeader));
            OnPropertyChanged(nameof(ManagedFoldersHeader));
            OnPropertyChanged(nameof(MirrorFieldEnabled));
            RemoveGroupCommand.RaiseCanExecuteChanged();
            BrowseServerRootCommand.RaiseCanExecuteChanged();
            BrowsePcRootCommand.RaiseCanExecuteChanged();
            BrowseNasRootCommand.RaiseCanExecuteChanged();
            CheckFoldersCommand.RaiseCanExecuteChanged();
            AddFromServerCommand.RaiseCanExecuteChanged();
            AddEmptyCommand.RaiseCanExecuteChanged();
            AddManagedFolderCommand.RaiseCanExecuteChanged();
            AddEmptyManagedFolderCommand.RaiseCanExecuteChanged();
            UpdateOverview(immediately: true);
        }
    }

    public bool HasSelectedGroup => SelectedGroup is not null;

    /// <summary>No group is selected (or there is none): the tabs show a hint instead of the folders and the files.</summary>
    public bool HasNoGroupSelected => SelectedGroup is null;

    /// <summary>"Folders of the group UKÁZKA 1".</summary>
    public string GroupFoldersHeader => SelectedGroup is null
        ? Strings.Settings_GroupFoldersSection
        : TextFormat.Format(Strings.Settings_GroupFoldersSection_Group, SelectedGroup.DisplayName);

    /// <summary>All folders of the selected group with full paths and whether they exist.</summary>
    public FolderOverviewViewModel Overview { get; }

    public RelayCommand AddGroupCommand { get; }

    public RelayCommand RemoveGroupCommand { get; }

    public RelayCommand BrowseServerRootCommand { get; }

    public RelayCommand BrowsePcRootCommand { get; }

    public RelayCommand BrowseNasRootCommand { get; }

    public RelayCommand CheckFoldersCommand { get; }

    // ---------- Managed files ----------

    /// <summary>"Files of the group UKÁZKA 1".</summary>
    public string TrackedFilesHeader => SelectedGroup is null
        ? Strings.Settings_TrackedFilesSection
        : TextFormat.Format(Strings.Settings_TrackedFilesSection_Group, SelectedGroup.DisplayName);

    public TrackedFileRowViewModel? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (SetProperty(ref _selectedFile, value))
                RemoveCommand.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand AddFromServerCommand { get; }

    public RelayCommand AddEmptyCommand { get; }

    public RelayCommand RemoveCommand { get; }

    // ---------- Managed folders (docs/rozbor_m3b.md, 3.2) ----------

    /// <summary>"Managed folders of the group UKÁZKA 1".</summary>
    public string ManagedFoldersHeader => SelectedGroup is null
        ? Strings.Settings_ManagedFoldersSection
        : TextFormat.Format(Strings.Settings_ManagedFoldersSection_Group, SelectedGroup.DisplayName);

    /// <summary>The folder whose overview is shown under the list.</summary>
    public ManagedFolderSettingsRow? SelectedManagedFolder
    {
        get => _selectedManagedFolder;
        set => SetSelectedManagedFolder(value, updateOverview: true);
    }

    public bool HasSelectedManagedFolder => SelectedManagedFolder is not null;

    public bool HasNoManagedFolderSelected => SelectedManagedFolder is null;

    /// <summary>"Folder Originals" above the overview of the selected managed folder.</summary>
    public string ManagedFolderOverviewHeader => SelectedManagedFolder is null
        ? string.Empty
        : TextFormat.Format(Strings.Settings_ManagedFolderOverview, SelectedManagedFolder.DisplayName);

    /// <summary>The selected managed folder on the server, the PC and the NAS with full paths and whether it exists.</summary>
    public ManagedFolderOverviewViewModel ManagedFolderOverview { get; }

    /// <summary>Hint under the overview: the first download creates a missing folder on the PC (in the temporary mode on the NAS).</summary>
    public string ManagedFolderHint => WorkingFoldersOnNas
        ? Strings.Settings_ManagedFolderOverview_HintOnNas
        : Strings.Settings_ManagedFolderOverview_Hint;

    public RelayCommand AddManagedFolderCommand { get; }

    public RelayCommand AddEmptyManagedFolderCommand { get; }

    public RelayCommand RemoveManagedFolderCommand { get; }

    public RelayCommand CheckManagedFolderCommand { get; }

    /// <summary>An empty row of a managed folder was added; the window starts editing its name.</summary>
    public event EventHandler<ManagedFolderSettingsRow>? EmptyManagedFolderAdded;

    // ---------- Folder names, synchronization and language ----------

    public string FolderNameServerBackup
    {
        get => _folderNameServerBackup;
        set => SetFolderName(ref _folderNameServerBackup, value);
    }

    public string FolderNameCurrent
    {
        get => _folderNameCurrent;
        set => SetFolderName(ref _folderNameCurrent, value);
    }

    public string FolderNameWorking
    {
        get => _folderNameWorking;
        set => SetFolderName(ref _folderNameWorking, value);
    }

    public string FolderNameBackup
    {
        get => _folderNameBackup;
        set => SetFolderName(ref _folderNameBackup, value);
    }

    public string FolderNameArchive
    {
        get => _folderNameArchive;
        set => SetFolderName(ref _folderNameArchive, value);
    }

    public bool AutoSyncToNas
    {
        get => _autoSyncToNas;
        set
        {
            if (SetProperty(ref _autoSyncToNas, value))
                OnPropertyChanged(nameof(AutoSyncAvailable));
        }
    }

    /// <summary>
    /// The automatic synchronization can be changed; in the temporary mode only while it is on, so that it can be
    /// switched off (Save reports it, docs/rozbor_m1c.md, 4.1).
    /// </summary>
    public bool AutoSyncAvailable => !WorkingFoldersOnNas || AutoSyncToNas;

    // ---------- Temporary mode: the working folders on the NAS ----------

    /// <summary>
    /// Temporary mode for the whole application on this computer (docs/rozbor_m1c.md, 4): the working folders – the root
    /// folder on the PC and its subfolders – are on the NAS. Switching changes no field by itself; what the mode does
    /// not use (the NAS as a mirror, the automatic synchronization) stays and Save reports it.
    /// </summary>
    public bool WorkingFoldersOnNas
    {
        get => _workingFoldersOnNas;
        set
        {
            if (!SetProperty(ref _workingFoldersOnNas, value))
                return;

            Overview.SetWorkingOnNas(value);
            ManagedFolderOverview.SetWorkingOnNas(value);
            OnPropertyChanged(nameof(ManagedFolderHint));
            OnPropertyChanged(nameof(ShowsNasMirror));
            OnPropertyChanged(nameof(ShowsMirrorRow));
            OnPropertyChanged(nameof(FolderHint));
            OnPropertyChanged(nameof(BrowsePcRootToolTip));
            OnPropertyChanged(nameof(AutoSyncAvailable));
            UpdateOverview(immediately: false);
        }
    }

    /// <summary>
    /// Hint under the switch with the names of the folders Current, Working, Backup and Archive as they are set – they
    /// may be in another language than the application. An empty name shows the role of the folder.
    /// </summary>
    public string WorkingFoldersOnNasHint => TextFormat.Format(
        Strings.Settings_WorkingFoldersOnNas_Hint,
        NameOrRole(FolderNameCurrent, Strings.Folder_Current),
        NameOrRole(FolderNameWorking, Strings.Folder_Working),
        NameOrRole(FolderNameBackup, Strings.Folder_Backup),
        NameOrRole(FolderNameArchive, Strings.Folder_Archive));

    /// <summary>The five rows of the NAS as a mirror in the overview; in the temporary mode the row Mirror stands instead.</summary>
    public bool ShowsNasMirror => !WorkingFoldersOnNas;

    /// <summary>The row Mirror of the temporary mode: the NAS as a mirror is not used.</summary>
    public bool ShowsMirrorRow => WorkingFoldersOnNas;

    /// <summary>The field of the row Mirror is active only while it holds a value, so that it can be cleared.</summary>
    public bool MirrorFieldEnabled => !string.IsNullOrWhiteSpace(SelectedGroup?.NasRoot);

    /// <summary>Hint under the overview of the folders.</summary>
    public string FolderHint => WorkingFoldersOnNas ? Strings.Settings_GroupFoldersSection_HintOnNas : Strings.Settings_GroupFoldersSection_Hint;

    /// <summary>Tooltip of … at the root folder on the PC; in the temporary mode it is the root folder of the working folders on the NAS.</summary>
    public string BrowsePcRootToolTip => WorkingFoldersOnNas ? Strings.Settings_BrowseWorkingRoot_ToolTip : Strings.Settings_BrowsePcRoot_ToolTip;

    /// <summary>Minutes of the automatic synchronization as typed; they are checked on Save.</summary>
    public string AutoSyncDelayText
    {
        get => _autoSyncDelayText;
        set => SetProperty(ref _autoSyncDelayText, value ?? string.Empty);
    }

    /// <summary>English, Deutsch, Čeština – the saved language is selected.</summary>
    public IReadOnlyList<LanguageOptionViewModel> Languages { get; }

    public AppLanguage SelectedLanguage => _language;

    // ---------- Updates (docs/rozbor_m5.md, 6.2) ----------

    /// <summary>After the start look for a new version.</summary>
    public bool CheckForUpdates
    {
        get => _checkForUpdates;
        set => SetProperty(ref _checkForUpdates, value);
    }

    public string CheckForUpdatesHint { get; } = TextFormat.Format(Strings.Settings_CheckForUpdates_Hint, Strings.App_Name);

    /// <summary>Check now and its result; the block is inactive where the application cannot be updated.</summary>
    public UpdateCheckViewModel Updates => _services.Updates;

    /// <summary>The block About the application (docs/rozbor_m5.md, 6.5).</summary>
    public AboutViewModel About => _services.About;

    // ---------- Errors and footer ----------

    /// <summary>Errors of the settings, one per line; empty when there are none.</summary>
    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetProperty(ref _errorText, value))
                OnPropertyChanged(nameof(HasErrors));
        }
    }

    public bool HasErrors => !string.IsNullOrEmpty(ErrorText);

    /// <summary>Checked settings after Save; null until then.</summary>
    public AppSettings? Result { get; private set; }

    public RelayCommand SaveCommand { get; }

    public RelayCommand CancelCommand { get; }

    /// <summary>The window closes: the overview stops waiting for the checks.</summary>
    public void Dispose()
    {
        Overview.Dispose();
        ManagedFolderOverview.Dispose();
        foreach (var group in Groups)
            group.PropertyChanged -= OnGroupPropertyChanged;
        if (_selectedManagedFolder is not null)
            _selectedManagedFolder.PropertyChanged -= OnManagedFolderPropertyChanged;
    }

    private static string NameOf(AppLanguage language) =>
        language == AppLanguage.German ? Strings.Language_German
        : language == AppLanguage.Czech ? Strings.Language_Czech
        : Strings.Language_English;

    private FolderGroupViewModel Attach(FolderGroupViewModel group)
    {
        group.PropertyChanged += OnGroupPropertyChanged;
        return group;
    }

    private void OnGroupPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, SelectedGroup))
            return;

        switch (e.PropertyName)
        {
            case nameof(FolderGroupViewModel.DisplayName):
                OnPropertyChanged(nameof(GroupFoldersHeader));
                OnPropertyChanged(nameof(TrackedFilesHeader));
                OnPropertyChanged(nameof(ManagedFoldersHeader));
                break;
            case nameof(FolderGroupViewModel.NasRoot):
                OnPropertyChanged(nameof(MirrorFieldEnabled));
                UpdateOverview(immediately: false);
                break;
            case nameof(FolderGroupViewModel.ServerRoot):
            case nameof(FolderGroupViewModel.PcRoot):
                UpdateOverview(immediately: false);
                break;
        }
    }

    private static string NameOrRole(string name, string role) => string.IsNullOrWhiteSpace(name) ? role : name.Trim();

    private void UpdateOverview(bool immediately)
    {
        var group = SelectedGroup?.ToModel();
        var names = CurrentFolderNames();
        Overview.Show(group, names, immediately);
        ManagedFolderOverview.Show(group, names, ManagedFolderName(), immediately);
    }

    private void UpdateManagedFolderOverview(bool immediately) =>
        ManagedFolderOverview.Show(SelectedGroup?.ToModel(), CurrentFolderNames(), ManagedFolderName(), immediately);

    /// <summary>Name of the selected managed folder, or null when none is selected or its name is empty.</summary>
    private string? ManagedFolderName() =>
        string.IsNullOrWhiteSpace(SelectedManagedFolder?.Name) ? null : SelectedManagedFolder.Name.Trim();

    private void SetSelectedManagedFolder(ManagedFolderSettingsRow? value, bool updateOverview)
    {
        var previous = _selectedManagedFolder;
        if (!SetProperty(ref _selectedManagedFolder, value, nameof(SelectedManagedFolder)))
            return;

        if (previous is not null)
            previous.PropertyChanged -= OnManagedFolderPropertyChanged;
        if (value is not null)
            value.PropertyChanged += OnManagedFolderPropertyChanged;

        OnPropertyChanged(nameof(HasSelectedManagedFolder));
        OnPropertyChanged(nameof(HasNoManagedFolderSelected));
        OnPropertyChanged(nameof(ManagedFolderOverviewHeader));
        RemoveManagedFolderCommand.RaiseCanExecuteChanged();
        CheckManagedFolderCommand.RaiseCanExecuteChanged();
        if (updateOverview)
            UpdateManagedFolderOverview(immediately: true);
    }

    /// <summary>The name of the selected managed folder is typed: the header follows, the folder is checked after a pause.</summary>
    private void OnManagedFolderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, SelectedManagedFolder) || e.PropertyName != nameof(ManagedFolderSettingsRow.Name))
            return;

        OnPropertyChanged(nameof(ManagedFolderOverviewHeader));
        UpdateManagedFolderOverview(immediately: false);
    }

    private FolderNames CurrentFolderNames() => new()
    {
        ServerBackup = FolderNameServerBackup.Trim(),
        Current = FolderNameCurrent.Trim(),
        Working = FolderNameWorking.Trim(),
        Backup = FolderNameBackup.Trim(),
        Archive = FolderNameArchive.Trim(),
    };

    /// <summary>A name typed by the user: from now on the names no longer follow the chosen language.</summary>
    private void SetFolderName(ref string field, string? value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (!SetProperty(ref field, value ?? string.Empty, propertyName))
            return;

        _folderNamesFollowLanguage = false;
        OnPropertyChanged(nameof(WorkingFoldersOnNasHint));
        UpdateOverview(immediately: false);
    }

    private void OnLanguageSelected(LanguageOptionViewModel selected)
    {
        _language = selected.Language;
        foreach (var option in Languages.Where(option => option != selected))
            option.Deselect();
        OnPropertyChanged(nameof(SelectedLanguage));

        if (!_folderNamesFollowLanguage)
            return;

        var names = FolderNames.Defaults(_language);
        SetProperty(ref _folderNameServerBackup, names.ServerBackup, nameof(FolderNameServerBackup));
        SetProperty(ref _folderNameCurrent, names.Current, nameof(FolderNameCurrent));
        SetProperty(ref _folderNameWorking, names.Working, nameof(FolderNameWorking));
        SetProperty(ref _folderNameBackup, names.Backup, nameof(FolderNameBackup));
        SetProperty(ref _folderNameArchive, names.Archive, nameof(FolderNameArchive));
        OnPropertyChanged(nameof(WorkingFoldersOnNasHint));
        UpdateOverview(immediately: false);
    }

    // ---------- Commands of the groups ----------

    private void AddGroup()
    {
        var group = Attach(new FolderGroupViewModel(new FolderGroup()));
        Groups.Add(group);
        SelectedGroup = group;
        GroupAdded?.Invoke(this, group);
    }

    /// <summary>
    /// Removes the group with its files and managed folders from the list; a group with files or managed folders only
    /// after a question. Nothing is deleted on disk.
    /// </summary>
    private void RemoveGroup()
    {
        var group = SelectedGroup;
        if (group is null)
            return;

        var question = group.ManagedFolderCount > 0
            ? TextFormat.Format(Strings.Settings_RemoveGroup_ConfirmFolders, group.DisplayName, group.FileCount, group.ManagedFolderCount)
            : group.FileCount > 0
                ? TextFormat.Format(Strings.Settings_RemoveGroup_Confirm, group.DisplayName, group.FileCount)
                : null;
        if (question is not null && !_services.Dialogs.Confirm(Strings.Settings_Title, question))
            return;

        var index = Groups.IndexOf(group);
        group.PropertyChanged -= OnGroupPropertyChanged;
        Groups.Remove(group);
        SelectedGroup = Groups.Count == 0 ? null : Groups[Math.Min(index, Groups.Count - 1)];
    }

    /// <summary>
    /// Chooses the main folder on the server and fills in what is empty: the name of the group by the name of the folder
    /// and the root folders on the PC and the NAS next to those of the last other group (docs/rozbor_m1b.md, 2.5).
    /// </summary>
    private void BrowseServerRoot()
    {
        var group = SelectedGroup;
        if (group is null)
            return;

        var initial = NullIfEmpty(group.ServerRoot) ?? ParentOfLastOther(group, g => g.ServerRoot);
        var folder = _services.Picker.PickFolder(Strings.Settings_PickServerRoot_Title, initial);
        if (folder is null)
            return;

        group.ServerRoot = folder;

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder.Trim()));
        if (string.IsNullOrWhiteSpace(name))
            return;

        if (string.IsNullOrWhiteSpace(group.Name))
            group.Name = name;
        if (string.IsNullOrWhiteSpace(group.PcRoot) && ParentOfLastOther(group, g => g.PcRoot) is { } pcParent)
            group.PcRoot = Path.Combine(pcParent, name);
        if (string.IsNullOrWhiteSpace(group.NasRoot) && ParentOfLastOther(group, g => g.NasRoot) is { } nasParent)
            group.NasRoot = Path.Combine(nasParent, name);
    }

    /// <summary>Chooses the root folder on the PC or the NAS; it starts in the current one or next to that of another group.</summary>
    private void BrowseRoot(FolderPlace place)
    {
        var group = SelectedGroup;
        if (group is null)
            return;

        var onNas = place == FolderPlace.Nas;
        Func<FolderGroupViewModel, string> root = onNas ? g => g.NasRoot : g => g.PcRoot;
        var initial = NullIfEmpty(root(group)) ?? ParentOfLastOther(group, root);
        var title = onNas ? Strings.Settings_PickNasRoot_Title
            : WorkingFoldersOnNas ? Strings.Settings_PickWorkingRoot_Title
            : Strings.Settings_PickPcRoot_Title;
        var folder = _services.Picker.PickFolder(title, initial);
        if (folder is null)
            return;

        if (onNas)
            group.NasRoot = folder;
        else
            group.PcRoot = folder;
    }

    /// <summary>The parent folder of the root folder of the last other group that has it as a full path.</summary>
    private string? ParentOfLastOther(FolderGroupViewModel group, Func<FolderGroupViewModel, string> root)
    {
        var other = Groups.Reverse().FirstOrDefault(g => !ReferenceEquals(g, group) && PathRules.IsFullPath(root(g)));
        return other is null ? null : Path.GetDirectoryName(PathRules.Normalize(root(other)));
    }

    // ---------- Commands of the files ----------

    /// <summary>
    /// Adds files chosen in the main folder of the group. A file that does not lie directly in it is not added (error);
    /// a file that is already in the group is skipped.
    /// </summary>
    private void AddFromServer()
    {
        var group = SelectedGroup;
        if (group is null)
            return;

        if (!PathRules.IsFullPath(group.ServerRoot))
        {
            ErrorText = Strings.Settings_Error_ServerRootFirst;
            return;
        }

        var serverRoot = group.ServerRoot.Trim();
        var paths = _services.Picker.PickFiles(Strings.Settings_PickServerFiles_Title, serverRoot, multiselect: true);
        if (paths is null)
            return;

        var errors = new List<string>();
        foreach (var path in paths)
        {
            if (!PathRules.IsFullPath(path) || !PathRules.IsDirectlyIn(serverRoot, path))
            {
                errors.Add(TextFormat.Format(Strings.Settings_Error_FileNotInServerRoot, path, serverRoot));
                continue;
            }

            var fileName = Path.GetFileName(path.Trim());
            if (group.Files.Any(f => string.Equals(f.FileName.Trim(), fileName, StringComparison.OrdinalIgnoreCase)))
                continue;

            var row = new TrackedFileRowViewModel(new TrackedFile
            {
                DisplayName = Path.GetFileNameWithoutExtension(fileName),
                FileName = fileName,
            });
            group.Files.Add(row);
            SelectedFile = row;
        }

        if (errors.Count > 0)
            ErrorText = string.Join(Environment.NewLine, errors);
    }

    /// <summary>A row for a file that is not on the server yet; its name is typed.</summary>
    private void AddEmpty()
    {
        if (SelectedGroup is null)
            return;

        var row = new TrackedFileRowViewModel(new TrackedFile());
        SelectedGroup.Files.Add(row);
        SelectedFile = row;
        EmptyFileAdded?.Invoke(this, row);
    }

    /// <summary>Removes the selected file from the list, without a question (as in M1); nothing is deleted on disk.</summary>
    private void Remove()
    {
        var files = SelectedGroup?.Files;
        if (files is null || SelectedFile is null)
            return;

        var index = files.IndexOf(SelectedFile);
        files.Remove(SelectedFile);
        SelectedFile = files.Count == 0 ? null : files[Math.Min(Math.Max(index, 0), files.Count - 1)];
    }

    // ---------- Commands of the managed folders ----------

    /// <summary>
    /// Adds a folder chosen in the main folder of the group (docs/rozbor_m3b.md, 3.2). A folder that does not lie directly
    /// in it – a deeper one, one elsewhere or the main folder itself – is not added (error); a folder that is already in
    /// the list is only selected. Nothing is created on the server.
    /// </summary>
    private void AddManagedFolder()
    {
        var group = SelectedGroup;
        if (group is null)
            return;

        if (!PathRules.IsFullPath(group.ServerRoot))
        {
            ErrorText = Strings.Settings_Error_ServerRootFirst;
            return;
        }

        var serverRoot = group.ServerRoot.Trim();
        var folder = _services.Picker.PickFolder(TextFormat.Format(Strings.Settings_PickManagedFolder_Title, group.DisplayName), serverRoot);
        if (folder is null)
            return;

        if (!PathRules.IsFullPath(folder) || !PathRules.IsDirectlyIn(serverRoot, folder))
        {
            ErrorText = TextFormat.Format(Strings.Settings_Error_FolderNotInServerRoot, folder, serverRoot);
            return;
        }

        var name = Path.GetFileName(PathRules.Normalize(folder));
        var existing = group.ManagedFolders.FirstOrDefault(f => string.Equals(f.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SelectedManagedFolder = existing;
            return;
        }

        var row = new ManagedFolderSettingsRow(new ManagedFolder { Name = name });
        group.ManagedFolders.Add(row);
        SelectedManagedFolder = row;
    }

    /// <summary>A row for a folder whose name is typed (e.g. when the server is not reachable now).</summary>
    private void AddEmptyManagedFolder()
    {
        if (SelectedGroup is null)
            return;

        var row = new ManagedFolderSettingsRow(new ManagedFolder());
        SelectedGroup.ManagedFolders.Add(row);
        SelectedManagedFolder = row;
        EmptyManagedFolderAdded?.Invoke(this, row);
    }

    /// <summary>Removes the selected managed folder from the list after a question; nothing is deleted anywhere.</summary>
    private void RemoveManagedFolder()
    {
        var folders = SelectedGroup?.ManagedFolders;
        var folder = SelectedManagedFolder;
        if (folders is null || folder is null)
            return;

        if (!_services.Dialogs.Confirm(Strings.Settings_Title, TextFormat.Format(Strings.Settings_RemoveManagedFolder_Question, folder.DisplayName)))
            return;

        var index = folders.IndexOf(folder);
        folders.Remove(folder);
        SelectedManagedFolder = folders.Count == 0 ? null : folders[Math.Min(Math.Max(index, 0), folders.Count - 1)];
    }

    // ---------- Save ----------

    private void Save()
    {
        var errors = new List<string>();

        var delayIsNumber = TryParseWholeNumber(AutoSyncDelayText, out var delay);
        if (!delayIsNumber)
            errors.Add(Strings.Settings_Error_AutoSyncDelayNotNumber);

        var settings = new AppSettings
        {
            SchemaVersion = AppSettings.CurrentSchemaVersion,
            Language = _language.Code,
            FolderNames = CurrentFolderNames(),
            Groups = Groups.Select(g => g.ToModel()).ToList(),
            AutoSyncToNas = AutoSyncToNas,
            AutoSyncDelayMinutes = delayIsNumber ? delay : _original.AutoSyncDelayMinutes,
            WorkingFoldersOnNas = WorkingFoldersOnNas,
            CheckForUpdates = CheckForUpdates,
        };

        if (errors.Count == 0)
            errors.AddRange([.. settings.Validate(_services.Drives), .. settings.ValidateProgramFolder(_services.ProgramFolder)]);

        if (errors.Count > 0)
        {
            ErrorText = string.Join(Environment.NewLine, errors);
            return;
        }

        ErrorText = string.Empty;
        Result = settings;
        CloseRequested?.Invoke(this, true);
    }

    private static bool TryParseWholeNumber(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
