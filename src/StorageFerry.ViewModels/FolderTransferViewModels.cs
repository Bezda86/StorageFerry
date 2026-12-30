// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// A file of a managed folder in the window of the download or the upload (docs/rozbor_m3b.md, 6.1 and 7.1): its path
/// from the managed folder with a checkbox, a grey note and the reason in red when it cannot be chosen.
/// </summary>
public sealed class FolderFileChoiceViewModel : ViewModelBase
{
    private bool _isSelected;

    public FolderFileChoiceViewModel(string relativePath, bool canSelect, bool selected, string? note = null, string? reason = null, string? toolTip = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(relativePath);

        RelativePath = TransferRules.Visible(relativePath);
        CanSelect = canSelect;
        _isSelected = canSelect && selected;
        Note = note ?? string.Empty;
        Reason = reason ?? string.Empty;
        ToolTip = toolTip is null ? null : TransferRules.Visible(toolTip);
    }

    /// <summary>For the window: a character that changes the direction of writing is written out.</summary>
    public string RelativePath { get; }

    public bool CanSelect { get; }

    /// <summary>Checked for the operation; a file that cannot be chosen is never checked.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value && CanSelect);
    }

    /// <summary>What else happens with the file (the lock on the server, the time of the copy on the PC), grey.</summary>
    public string Note { get; }

    public bool HasNote => Note.Length > 0;

    /// <summary>Why the file cannot be chosen (red).</summary>
    public string Reason { get; }

    public bool IsBlocked => !CanSelect;

    /// <summary>The full path of the target (the window of the upload), or null.</summary>
    public string? ToolTip { get; }
}

/// <summary>
/// A group of the files of a managed folder (New, Changed, Deleted – return, Cannot be …) with its checkbox: all, none or
/// a part of its files. Checking it chooses all its files; a group of files that cannot be chosen has no checkbox.
/// </summary>
public sealed class FolderFileGroupViewModel : ViewModelBase
{
    public FolderFileGroupViewModel(string header, IReadOnlyList<FolderFileChoiceViewModel> files, string? warning = null)
    {
        ArgumentNullException.ThrowIfNull(files);

        Header = header;
        Files = files;
        Warning = warning ?? string.Empty;
        foreach (var file in files)
            file.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(FolderFileChoiceViewModel.IsSelected))
                    return;
                OnPropertyChanged(nameof(IsSelected));
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            };
    }

    /// <summary>A file of the group was checked or unchecked.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>"New (2)".</summary>
    public string Header { get; }

    public IReadOnlyList<FolderFileChoiceViewModel> Files { get; }

    public bool CanSelect => Files.Any(file => file.CanSelect);

    public bool IsBlocked => !CanSelect;

    /// <summary>An orange sentence under the files (the window of the upload: the previous versions are not saved).</summary>
    public string Warning { get; }

    public bool HasWarning => Warning.Length > 0;

    /// <summary>All (true), none (false) or a part (null) of the files that can be chosen; a part becomes all when clicked.</summary>
    public bool? IsSelected
    {
        get => TriState.Of(Files);
        set => TriState.Set(Files, value, TriState.Of(Files));
    }
}

/// <summary>The sentences about a mass change of a managed folder (CLAUDE.md, rule 12; docs/rozbor_m4c.md, 3.3).</summary>
internal static class MassChangeTexts
{
    /// <summary>For the window of the download and the upload; empty when nothing of the folder can be overwritten anyway.</summary>
    public static string InWindow(MassChange? change, int changedFiles) =>
        change is null || changedFiles == 0 ? string.Empty : TextFormat.Format(Strings.Folder_MassChange, change.Changed, change.Known);

    /// <summary>The question before so many files are overwritten; <paramref name="target"/> is the full path of the folder they are in.</summary>
    public static string Question(string folderName, MassChange change, string? target)
    {
        ArgumentNullException.ThrowIfNull(change);
        return TextFormat.Format(Strings.MassChange_Question, folderName, change.Changed, change.Known, target);
    }
}

/// <summary>The checkbox with three states over files that can be chosen (docs/rozbor_m3b.md, 6.1).</summary>
internal static class TriState
{
    public static bool? Of(IEnumerable<FolderFileChoiceViewModel> files)
    {
        var selectable = files.Where(file => file.CanSelect).ToList();
        var selected = selectable.Count(file => file.IsSelected);
        return selected == 0 ? false : selected == selectable.Count ? true : null;
    }

    /// <summary>
    /// True checks all, false unchecks all – except a click on a part, which WPF reports as false: it checks all, as in
    /// the trees of Windows.
    /// </summary>
    public static void Set(IEnumerable<FolderFileChoiceViewModel> files, bool? value, bool? current)
    {
        var select = value == true || (value == false && current is null);
        foreach (var file in files.Where(file => file.CanSelect))
            file.IsSelected = select;
    }

    /// <summary>At most 10 paths in one sentence, then "and 3 more".</summary>
    public static string Names(IReadOnlyList<string> names)
    {
        const int max = 10;
        var text = string.Join(", ", names.Take(max));
        return names.Count > max ? text + " " + TextFormat.Format(Strings.Log_Unmanaged_More, names.Count - max) : text;
    }
}

/// <summary>
/// A managed folder in the window of the download (docs/rozbor_m3b.md, 6.1 and 16): its badge, what is copied where, the
/// warning without a backup, the new subfolders for the checked files, the baselines and the expandable list of its files
/// in groups. The checkbox of the folder: all, none or a part of its files; the baselines are saved when it is not empty.
/// </summary>
public sealed class DownloadFolderItemViewModel : ViewModelBase
{
    private readonly List<(FolderFileChoiceViewModel Choice, FolderDownloadFile File)> _files = [];
    private readonly bool _workingFoldersOnNas;
    private bool _baselinesSelected = true;
    private bool _isExpanded;

    public DownloadFolderItemViewModel(FolderDownloadItem plan, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(plan);

        Plan = plan;
        _workingFoldersOnNas = workingFoldersOnNas;
        StatusText = ManagedFolderRowViewModel.StatusTextOf(plan.Check.State, workingFoldersOnNas);
        Kind = plan.Check.Kind;

        var groups = new List<FolderFileGroupViewModel>();
        AddGroup(groups, FolderDownloadAction.New, Strings.Download_Folder_GroupNew);
        AddGroup(groups, FolderDownloadAction.Changed, Strings.Download_Folder_GroupChanged);
        AddGroup(groups, FolderDownloadAction.Return, workingFoldersOnNas ? Strings.Download_Folder_GroupReturn_OnNas : Strings.Download_Folder_GroupReturn);
        AddGroup(groups, FolderDownloadAction.Blocked, Strings.Download_Folder_GroupBlocked);
        Groups = groups;
        foreach (var group in groups)
            group.SelectionChanged += (_, _) => OnSelectionChanged();

        var listed = _files.Count;
        FilesHeader = TextFormat.Format(Strings.Folder_Files, listed);
        _isExpanded = listed is > 0 and <= 10;

        var newFiles = plan.Count(FolderDownloadAction.New);
        var changedFiles = plan.Count(FolderDownloadAction.Changed);
        CopiesText = newFiles + changedFiles > 0 ? TextFormat.Format(Strings.Download_Folder_Copies, plan.Item.PcFolder, newFiles, changedFiles) : string.Empty;
        NoBackupText = changedFiles > 0 ? workingFoldersOnNas ? Strings.Download_Folder_NoBackup_OnNas : Strings.Download_Folder_NoBackup : string.Empty;
        MassChangeText = MassChangeTexts.InWindow(plan.MassChange, changedFiles);
        var baselines = plan.Count(FolderDownloadAction.Baseline);
        BaselinesText = baselines > 0 ? TextFormat.Format(Strings.Download_Folder_Baselines, baselines) : string.Empty;
    }

    /// <summary>The checkbox of the folder or of one of its files changed.</summary>
    public event EventHandler? SelectionChanged;

    public FolderDownloadItem Plan { get; }

    public string Name => Plan.Item.Name;

    public string GroupName => Plan.Item.GroupName;

    /// <summary>Text and color of the badge, as in the main window (template File.StatusBadge).</summary>
    public string StatusText { get; }

    public FileStatusKind Kind { get; }

    /// <summary>Something of the folder can be downloaded or saved; otherwise the folder is grey.</summary>
    public bool CanDownload => Plan.CanDownload && Plan.HasWork;

    /// <summary>Why nothing of the folder can be downloaded (red): unavailable, missing on the server, an error.</summary>
    public string Reason => Plan.Blocked ?? string.Empty;

    public bool IsBlocked => !Plan.CanDownload;

    /// <summary>"Nothing new on the server." – the folder is known, but there is nothing to do (grey).</summary>
    public bool IsNothing => Plan.CanDownload && Plan.Files.Count == 0;

    /// <summary>"From the server to D:\…\Originals: new files: 3, changed: 2."</summary>
    public string CopiesText { get; }

    public bool HasCopies => CopiesText.Length > 0;

    /// <summary>Changed files overwrite the copies on the PC without a backup (orange).</summary>
    public string NoBackupText { get; }

    public bool HasNoBackup => NoBackupText.Length > 0;

    /// <summary>Why the changed files are not checked: too many of them changed at once (orange; CLAUDE.md, rule 12).</summary>
    public string MassChangeText { get; }

    public bool HasMassChange => MassChangeText.Length > 0;

    /// <summary>The subfolders the download creates on the PC for the checked files; empty when none.</summary>
    public string NewSubfoldersText
    {
        get
        {
            var folders = SelectedFiles()
                .SelectMany(file => file.NewFolders)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return folders.Count == 0
                ? string.Empty
                : TextFormat.Format(_workingFoldersOnNas ? Strings.Download_Folder_NewSubfolders_OnNas : Strings.Download_Folder_NewSubfolders, TriState.Names(folders));
        }
    }

    public bool HasNewSubfolders => NewSubfoldersText.Length > 0;

    /// <summary>"The baseline is saved for files that are the same on both sides: 290."</summary>
    public string BaselinesText { get; }

    public bool HasBaselines => BaselinesText.Length > 0;

    /// <summary>"Files (7)" – the files in the groups.</summary>
    public string FilesHeader { get; }

    public bool HasFiles => _files.Count > 0;

    /// <summary>The list of the files is open; a long one starts closed.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public IReadOnlyList<FolderFileGroupViewModel> Groups { get; }

    /// <summary>Checked files of the folder (without the baselines).</summary>
    public int SelectedCount => _files.Count(file => file.Choice.IsSelected);

    /// <summary>Files that cannot be downloaded; a folder that cannot be downloaded at all counts as one.</summary>
    public int BlockedCount => IsBlocked ? 1 : _files.Count(file => file.Choice.IsBlocked);

    /// <summary>The folder takes part in the download: a checked file, or the baselines of a checked folder.</summary>
    public bool HasChoice => SelectedCount > 0 || (IsSelected != false && Plan.Count(FolderDownloadAction.Baseline) > 0);

    /// <summary>
    /// All (true), none (false) or a part (null) of the files that can be chosen. A folder with only baselines to save
    /// has a plain checkbox; checking a folder never checks what cannot be downloaded.
    /// </summary>
    public bool? IsSelected
    {
        get
        {
            if (!CanDownload)
                return false;
            var choices = _files.Select(file => file.Choice).ToList();
            return choices.Any(choice => choice.CanSelect) ? TriState.Of(choices) : _baselinesSelected;
        }
        set
        {
            if (!CanDownload)
                return;
            var choices = _files.Select(file => file.Choice).ToList();
            if (choices.Any(choice => choice.CanSelect))
            {
                TriState.Set(choices, value, IsSelected);
                return;
            }

            _baselinesSelected = value == true;
            OnSelectionChanged();
        }
    }

    /// <summary>The chosen files with the baselines, or null when the folder does not take part.</summary>
    public FolderDownloadChoice? Choice()
    {
        if (!HasChoice)
            return null;
        var files = Plan.Files
            .Where(file => file.Action == FolderDownloadAction.Baseline || _files.Any(pair => pair.File == file && pair.Choice.IsSelected))
            .ToList();
        return new FolderDownloadChoice(Plan, files);
    }

    private IEnumerable<FolderDownloadFile> SelectedFiles() => _files.Where(file => file.Choice.IsSelected).Select(file => file.File);

    private void AddGroup(List<FolderFileGroupViewModel> groups, FolderDownloadAction action, string headerFormat)
    {
        var files = Plan.Files.Where(file => file.Action == action).ToList();
        if (files.Count == 0)
            return;

        var choices = new List<FolderFileChoiceViewModel>(files.Count);
        foreach (var file in files)
        {
            var choice = new FolderFileChoiceViewModel(file.RelativePath, canSelect: action != FolderDownloadAction.Blocked, file.SelectedByDefault, file.Note, file.Blocked);
            choices.Add(choice);
            _files.Add((choice, file));
        }
        groups.Add(new FolderFileGroupViewModel(TextFormat.Format(headerFormat, files.Count), choices));
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(IsSelected));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(NewSubfoldersText));
        OnPropertyChanged(nameof(HasNewSubfolders));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// A managed folder in the window of the upload (docs/rozbor_m3b.md, 7.1 and 16) – every write to the server is shown
/// (CLAUDE.md, rule 1): the new files, the new subfolders on the server with their full paths for the checked files, the
/// files overwritten without a backup with the orange warning, the files deleted on the server that can be returned and
/// the files that cannot be uploaded. The lists are always open. The checkbox of the folder: all, none or a part of its
/// files; the baselines are saved when a file of the folder is checked (4.5).
/// </summary>
public sealed class UploadFolderItemViewModel : ViewModelBase
{
    private readonly List<(FolderFileChoiceViewModel Choice, FolderUploadFile File)> _files = [];

    public UploadFolderItemViewModel(FolderUploadItem plan, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(plan);

        Plan = plan;
        StatusText = ManagedFolderRowViewModel.StatusTextOf(plan.Check.State, workingFoldersOnNas);
        Kind = plan.Check.Kind;

        NewGroups = Groups(FolderUploadAction.New, Strings.Upload_Folder_New);
        var later = new List<FolderFileGroupViewModel>();
        later.AddRange(Groups(FolderUploadAction.Changed, Strings.Upload_Folder_Overwritten, Strings.Upload_Folder_NoBackupWarning));
        later.AddRange(Groups(FolderUploadAction.Return, Strings.Upload_Folder_Return));
        later.AddRange(Groups(FolderUploadAction.Blocked, Strings.Upload_Folder_Blocked));
        LaterGroups = later;
        foreach (var group in NewGroups.Concat(LaterGroups))
            group.SelectionChanged += (_, _) => OnSelectionChanged();

        MassChangeText = MassChangeTexts.InWindow(plan.MassChange, plan.Count(FolderUploadAction.Changed));
        var baselines = plan.Count(FolderUploadAction.Baseline);
        BaselinesText = baselines > 0 ? TextFormat.Format(Strings.Upload_Folder_Baselines, baselines) : string.Empty;
    }

    /// <summary>The checkbox of the folder or of one of its files changed.</summary>
    public event EventHandler? SelectionChanged;

    public FolderUploadItem Plan { get; }

    public string Name => Plan.Item.Name;

    public string GroupName => Plan.Item.GroupName;

    /// <summary>Text and color of the badge, as in the main window (template File.StatusBadge).</summary>
    public string StatusText { get; }

    public FileStatusKind Kind { get; }

    /// <summary>Something of the folder can be uploaded; otherwise the folder is grey.</summary>
    public bool CanUpload => Plan.CanUpload && _files.Any(file => file.Choice.CanSelect);

    /// <summary>Why nothing of the folder can be uploaded (red): unavailable, missing on the server, an error.</summary>
    public string Reason => Plan.Blocked ?? string.Empty;

    public bool IsBlocked => !Plan.CanUpload;

    /// <summary>Why the changed files are not checked: too many of them changed at once (orange; CLAUDE.md, rule 12).</summary>
    public string MassChangeText { get; }

    public bool HasMassChange => MassChangeText.Length > 0;

    /// <summary>The group of the new files – before the new subfolders they need (the mockup of 16); empty or one.</summary>
    public IReadOnlyList<FolderFileGroupViewModel> NewGroups { get; }

    /// <summary>The groups after the new subfolders: overwritten without a backup, deleted on the server – return, cannot be uploaded.</summary>
    public IReadOnlyList<FolderFileGroupViewModel> LaterGroups { get; }

    /// <summary>"New subfolders on the server (1):"</summary>
    public string NewSubfoldersHeader => TextFormat.Format(Strings.Upload_Folder_NewSubfolders, NewSubfolders.Count);

    /// <summary>Full paths of the subfolders the upload creates on the server for the checked files, from the top.</summary>
    public IReadOnlyList<string> NewSubfolders =>
        _files.Where(file => file.Choice.IsSelected)
            .SelectMany(file => file.File.NewFolders)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(folder => Path.Combine(Plan.Item.ServerFolder!, folder))
            .ToList();

    public bool HasNewSubfolders => NewSubfolders.Count > 0;

    /// <summary>"The baseline is saved for files that are the same on both sides: 3."</summary>
    public string BaselinesText { get; }

    public bool HasBaselines => BaselinesText.Length > 0;

    /// <summary>Checked files of the folder (without the baselines).</summary>
    public int SelectedCount => _files.Count(file => file.Choice.IsSelected);

    /// <summary>Files that cannot be uploaded; a folder that cannot be uploaded at all counts as one.</summary>
    public int BlockedCount => IsBlocked ? 1 : _files.Count(file => file.Choice.IsBlocked);

    /// <summary>The folder takes part in the upload: a file is checked (the baselines go with it, 4.5).</summary>
    public bool HasChoice => SelectedCount > 0;

    /// <summary>All (true), none (false) or a part (null) of the files that can be uploaded; never what cannot be.</summary>
    public bool? IsSelected
    {
        get => CanUpload ? TriState.Of(_files.Select(file => file.Choice)) : false;
        set
        {
            if (CanUpload)
                TriState.Set(_files.Select(file => file.Choice).ToList(), value, IsSelected);
        }
    }

    /// <summary>The chosen files with the baselines, or null when the folder does not take part.</summary>
    public FolderUploadChoice? Choice()
    {
        if (!HasChoice)
            return null;
        var files = Plan.Files
            .Where(file => file.Action == FolderUploadAction.Baseline || _files.Any(pair => pair.File == file && pair.Choice.IsSelected))
            .ToList();
        return new FolderUploadChoice(Plan, files);
    }

    private List<FolderFileGroupViewModel> Groups(FolderUploadAction action, string headerFormat, string? warning = null)
    {
        var files = Plan.Files.Where(file => file.Action == action).ToList();
        if (files.Count == 0)
            return [];

        var choices = new List<FolderFileChoiceViewModel>(files.Count);
        foreach (var file in files)
        {
            var choice = new FolderFileChoiceViewModel(file.RelativePath, canSelect: action != FolderUploadAction.Blocked, file.SelectedByDefault, file.Note, file.Blocked, file.Target);
            choices.Add(choice);
            _files.Add((choice, file));
        }
        return [new FolderFileGroupViewModel(TextFormat.Format(headerFormat, files.Count), choices, warning)];
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(IsSelected));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(NewSubfolders));
        OnPropertyChanged(nameof(NewSubfoldersHeader));
        OnPropertyChanged(nameof(HasNewSubfolders));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}
