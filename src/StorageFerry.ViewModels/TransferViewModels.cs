// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// Window Download from company – selection (docs/rozbor_m3.md, 2.1): all active files with their status, checked by
/// default by their status; files that cannot be downloaded are grey with the reason and cannot be checked. Download
/// selected needs at least one checked file; Esc or Cancel closes the window without a result.
/// </summary>
public sealed class DownloadViewModel : ViewModelBase
{
    public DownloadViewModel(IReadOnlyList<DownloadPlanItem> plan, FolderNames names, bool workingFoldersOnNas)
        : this(plan, [], names, workingFoldersOnNas)
    {
    }

    /// <summary>
    /// The same with the managed folders after the files (docs/rozbor_m3b.md, 6.1): each folder as one item with its
    /// files in groups; the header says that they are copied without backups.
    /// </summary>
    public DownloadViewModel(IReadOnlyList<DownloadPlanItem> plan, IReadOnlyList<FolderDownloadItem> folders, FolderNames names, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(names);

        Items = plan.Select(item => new DownloadItemViewModel(item, workingFoldersOnNas)).ToList();
        foreach (var item in Items)
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DownloadItemViewModel.IsSelected))
                    OnChoiceChanged();
            };

        Folders = folders.Select(folder => new DownloadFolderItemViewModel(folder, workingFoldersOnNas)).ToList();
        foreach (var folder in Folders)
            folder.SelectionChanged += (_, _) => OnChoiceChanged();

        Explanation = TextFormat.Format(Strings.Download_Explanation, names.Backup.Trim(), names.Current.Trim(), names.Working.Trim());
        FoldersExplanation = workingFoldersOnNas ? Strings.Download_FoldersExplanation_OnNas : Strings.Download_FoldersExplanation;
        ConfirmCommand = new RelayCommand(Confirm, () => SelectedCount > 0 || Folders.Any(folder => folder.HasChoice));
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, false));
    }

    /// <summary>The window closes: true = download the checked files, false = cancel.</summary>
    public event EventHandler<bool>? CloseRequested;

    public string Explanation { get; }

    /// <summary>The sentence of the header about the managed folders (no backups, a changed copy is never overwritten).</summary>
    public string FoldersExplanation { get; }

    public bool HasFolders => Folders.Count > 0;

    public IReadOnlyList<DownloadItemViewModel> Items { get; }

    /// <summary>The managed folders after the files.</summary>
    public IReadOnlyList<DownloadFolderItemViewModel> Folders { get; }

    /// <summary>Checked managed files and checked files of the managed folders.</summary>
    public int SelectedCount => Items.Count(item => item.IsSelected) + Folders.Sum(folder => folder.SelectedCount);

    public int BlockedCount => Items.Count(item => !item.CanDownload) + Folders.Sum(folder => folder.BlockedCount);

    /// <summary>"Selected for download: 3, cannot be downloaded: 2".</summary>
    public string SummaryText => TextFormat.Format(Strings.Download_Summary, SelectedCount, BlockedCount);

    /// <summary>The checked files after Download selected; null until then.</summary>
    public IReadOnlyList<DownloadPlanItem>? Result { get; private set; }

    /// <summary>The managed folders that take part, with their checked files and baselines, after Download selected.</summary>
    public IReadOnlyList<FolderDownloadChoice> FolderResult { get; private set; } = [];

    public RelayCommand ConfirmCommand { get; }

    public RelayCommand CancelCommand { get; }

    private void OnChoiceChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SummaryText));
        ConfirmCommand?.RaiseCanExecuteChanged();
    }

    private void Confirm()
    {
        Result = Items.Where(item => item.IsSelected).Select(item => item.Plan).ToList();
        FolderResult = Folders.Select(folder => folder.Choice()).OfType<FolderDownloadChoice>().ToList();
        CloseRequested?.Invoke(this, true);
    }
}

/// <summary>A file in the window of the download: the badge of its status, what happens, the warning or the reason.</summary>
public sealed class DownloadItemViewModel : ViewModelBase
{
    private bool _isSelected;

    public DownloadItemViewModel(DownloadPlanItem plan, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(plan);

        Plan = plan;
        StatusText = FileRowViewModel.StatusTextOf(plan.Check.State, plan.Check.PcModified, workingFoldersOnNas);
        Kind = plan.Check.Kind;
        _isSelected = plan.CanDownload && plan.SelectedByDefault;
    }

    public DownloadPlanItem Plan { get; }

    public string Name => Plan.Item.File.EffectiveName;

    /// <summary>Text and color of the badge, as in the main window (template File.StatusBadge).</summary>
    public string StatusText { get; }

    public FileStatusKind Kind { get; }

    public bool CanDownload => Plan.CanDownload;

    /// <summary>Checked for the download; a file that cannot be downloaded is never checked.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value && CanDownload);
    }

    /// <summary>What happens with the file, sentence by sentence on lines.</summary>
    public string LinesText => string.Join(Environment.NewLine, Plan.Lines);

    public bool HasLines => Plan.Lines.Count > 0;

    /// <summary>The working copy with changes is overwritten (orange).</summary>
    public string Warning => Plan.Warning ?? string.Empty;

    public bool HasWarning => Plan.Warning is not null;

    /// <summary>Why the file cannot be downloaded (red).</summary>
    public string Reason => Plan.Blocked ?? string.Empty;

    public bool IsBlocked => !CanDownload;
}

/// <summary>
/// Window Upload to company – confirmation (docs/rozbor_m3.md, 2.2; reference: UploadConfirmViewModel): the working copies
/// with changes, each with both writes to the server; the blocked ones are grey with the reason and cannot be checked.
/// </summary>
public sealed class UploadConfirmViewModel : ViewModelBase
{
    public UploadConfirmViewModel(IReadOnlyList<UploadCandidate> candidates, FolderNames names, bool workingFoldersOnNas)
        : this(candidates, [], names, workingFoldersOnNas)
    {
    }

    /// <summary>
    /// The same with the managed folders after the files (docs/rozbor_m3b.md, 7.1): each folder as one item with all its
    /// writes to the server; the header says that they are written without backups.
    /// </summary>
    public UploadConfirmViewModel(IReadOnlyList<UploadCandidate> candidates, IReadOnlyList<FolderUploadItem> folders, FolderNames names, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(names);

        Items = candidates.Select(candidate => new UploadItemViewModel(candidate, workingFoldersOnNas)).ToList();
        foreach (var item in Items)
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(UploadItemViewModel.IsSelected))
                    OnChoiceChanged();
            };

        Folders = folders.Select(folder => new UploadFolderItemViewModel(folder, workingFoldersOnNas)).ToList();
        foreach (var folder in Folders)
            folder.SelectionChanged += (_, _) => OnChoiceChanged();

        Explanation = TextFormat.Format(Strings.Upload_Explanation, names.ServerBackup.Trim(), names.Backup.Trim(), names.Current.Trim());
        ConfirmCommand = new RelayCommand(Confirm, () => SelectedCount > 0);
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, false));
    }

    /// <summary>The window closes: true = upload the checked files, false = cancel.</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>Both writes of a managed file; shown when the window has managed files.</summary>
    public string Explanation { get; }

    public bool HasItems => Items.Count > 0;

    /// <summary>The sentence of the header about the managed folders (no backups, nothing is deleted).</summary>
    public string FoldersExplanation => Strings.Upload_FoldersExplanation;

    public bool HasFolders => Folders.Count > 0;

    public IReadOnlyList<UploadItemViewModel> Items { get; }

    /// <summary>The managed folders after the files.</summary>
    public IReadOnlyList<UploadFolderItemViewModel> Folders { get; }

    /// <summary>Checked managed files and checked files of the managed folders.</summary>
    public int SelectedCount => Items.Count(item => item.IsSelected) + Folders.Sum(folder => folder.SelectedCount);

    public int BlockedCount => Items.Count(item => !item.CanUpload) + Folders.Sum(folder => folder.BlockedCount);

    /// <summary>"Selected for upload: 1, cannot be uploaded: 1" (reference).</summary>
    public string SummaryText => TextFormat.Format(Strings.Upload_Summary, SelectedCount, BlockedCount);

    /// <summary>The checked files after Upload selected; null until then.</summary>
    public IReadOnlyList<UploadCandidate>? Result { get; private set; }

    /// <summary>The managed folders that take part, with their checked files and baselines, after Upload selected.</summary>
    public IReadOnlyList<FolderUploadChoice> FolderResult { get; private set; } = [];

    public RelayCommand ConfirmCommand { get; }

    public RelayCommand CancelCommand { get; }

    private void OnChoiceChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SummaryText));
        ConfirmCommand?.RaiseCanExecuteChanged();
    }

    private void Confirm()
    {
        Result = Items.Where(item => item.IsSelected).Select(item => item.Candidate).ToList();
        FolderResult = Folders.Select(folder => folder.Choice()).OfType<FolderUploadChoice>().ToList();
        CloseRequested?.Invoke(this, true);
    }
}

/// <summary>A file in the window of the upload: the badge, both writes to the server and the versions, or the reason.</summary>
public sealed class UploadItemViewModel : ViewModelBase
{
    private bool _isSelected;

    public UploadItemViewModel(UploadCandidate candidate, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        Candidate = candidate;
        StatusText = FileRowViewModel.StatusTextOf(candidate.Check.State, candidate.Check.PcModified, workingFoldersOnNas);
        Kind = candidate.Check.Kind;
        _isSelected = candidate.CanUpload;
    }

    public UploadCandidate Candidate { get; }

    public string Name => Candidate.Item.File.EffectiveName;

    public string StatusText { get; }

    public FileStatusKind Kind { get; }

    public bool CanUpload => Candidate.CanUpload;

    /// <summary>Checked for the upload; a blocked file is never checked (reference).</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value && CanUpload);
    }

    /// <summary>Both writes to the server (or the new file) and the versions, on lines.</summary>
    public string LinesText => string.Join(Environment.NewLine, Candidate.Lines);

    public bool HasLines => Candidate.Lines.Count > 0;

    /// <summary>Why the file cannot be uploaded (red).</summary>
    public string Reason => Candidate.Blocked ?? string.Empty;

    public bool IsBlocked => !CanUpload;
}
