// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// View model of the window Folder files (ManagedFolderWindow, docs/rozbor_m3b.md, 5.3): the files of the last check of a
/// managed folder sorted by their status and path, by default only those with a change. It is only for reading – the
/// buttons open the folder in Explorer, nothing is changed or created. After a new check of the folder (F5, also in the
/// window) it shows the new result.
/// </summary>
public sealed class ManagedFolderViewModel : ViewModelBase, IDisposable
{
    /// <summary>Shown instead of a path that is not there; a symbol, the same in every language.</summary>
    private const string NoPath = "–";

    private readonly ManagedFolderRowViewModel _row;
    private readonly Func<FolderPlace, string?, Task>? _open;
    private IReadOnlyList<FolderFileRowViewModel> _all = [];
    private bool _onlyChanges = true;
    private FolderFileRowViewModel? _selectedFile;
    private string _statusText = string.Empty;
    private FileStatusKind _kind;
    private string _detail = string.Empty;
    private string _skippedText = string.Empty;

    /// <param name="row">The row of the folder in the main window with the result of its last check.</param>
    /// <param name="open">Opens the managed folder on the server or on the PC in Explorer, with the file of the relative path selected (null = the folder only).</param>
    /// <param name="checkServer">Check server (F5) of the main window, also from this window.</param>
    public ManagedFolderViewModel(ManagedFolderRowViewModel row, Func<FolderPlace, string?, Task>? open = null, ICommand? checkServer = null)
    {
        ArgumentNullException.ThrowIfNull(row);

        _row = row;
        _open = open;
        CheckServerCommand = checkServer;
        var item = row.Item;
        var onNas = row.WorkingFoldersOnNas;

        Title = TextFormat.Format(Strings.FolderWindow_Title, row.Name);
        Header = TextFormat.Format(Strings.FolderWindow_Header, row.Name, row.GroupName);
        Paths =
        [
            new FolderLineViewModel(FolderTexts.Place(FolderPlace.Server), string.Empty, item.ServerFolder ?? NoPath),
            new FolderLineViewModel(FolderTexts.Place(onNas ? FolderPlace.Nas : FolderPlace.Pc), string.Empty, item.PcFolder ?? NoPath),
        ];
        ColumnPcHeader = onNas ? Strings.FolderWindow_ColumnPc_OnNas : Strings.FolderWindow_ColumnPc;
        OpenOnPcText = onNas ? Strings.FolderWindow_OpenOnPc_OnNas : Strings.FolderWindow_OpenOnPc;

        OpenOnServerCommand = new AsyncRelayCommand(() => OpenAsync(FolderPlace.Server), () => _open is not null && item.ServerFolder is not null);
        OpenOnPcCommand = new AsyncRelayCommand(() => OpenAsync(FolderPlace.Pc), () => _open is not null && item.PcFolder is not null);

        ShowResult();
        _row.PropertyChanged += OnRowChanged;
    }

    /// <summary>"Files of the folder Originals".</summary>
    public string Title { get; }

    /// <summary>"Managed folder Originals of the group UKÁZKA 1".</summary>
    public string Header { get; }

    /// <summary>The folder on the server and on the PC (in the temporary mode on the NAS).</summary>
    public IReadOnlyList<FolderLineViewModel> Paths { get; }

    /// <summary>The summary badge and the details as in the main window.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public FileStatusKind Kind
    {
        get => _kind;
        private set => SetProperty(ref _kind, value);
    }

    public string Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    /// <summary>"Skipped: 3 – system, temporary and hidden files"; empty when nothing was skipped.</summary>
    public string SkippedText
    {
        get => _skippedText;
        private set
        {
            if (SetProperty(ref _skippedText, value))
                OnPropertyChanged(nameof(ShowsSkipped));
        }
    }

    public bool ShowsSkipped => SkippedText.Length > 0;

    /// <summary>Header of the column of the PC: On the PC, in the temporary mode On the NAS.</summary>
    public string ColumnPcHeader { get; }

    public string OpenOnPcText { get; }

    /// <summary>Check server (F5) of the main window; the window then shows the new result.</summary>
    public ICommand? CheckServerCommand { get; }

    /// <summary>Only files with a change (on by default): the unchanged ones are hidden.</summary>
    public bool OnlyChanges
    {
        get => _onlyChanges;
        set
        {
            if (SetProperty(ref _onlyChanges, value))
                ShowFiles();
        }
    }

    /// <summary>The files shown: sorted by their status (what needs attention first) and path.</summary>
    public ObservableCollection<FolderFileRowViewModel> Files { get; } = new();

    public FolderFileRowViewModel? SelectedFile
    {
        get => _selectedFile;
        set => SetProperty(ref _selectedFile, value);
    }

    /// <summary>All files of the last check, also the unchanged ones.</summary>
    public int AllFilesCount => _all.Count;

    public AsyncRelayCommand OpenOnServerCommand { get; }

    public AsyncRelayCommand OpenOnPcCommand { get; }

    public void Dispose() => _row.PropertyChanged -= OnRowChanged;

    /// <summary>Explorer with the selected file when it is on that side, otherwise the folder; nothing is created.</summary>
    private Task OpenAsync(FolderPlace place)
    {
        var file = SelectedFile;
        var onThatSide = place == FolderPlace.Server ? file?.Result.Server : file?.Result.Pc;
        return _open!(place, onThatSide is null ? null : file!.Result.RelativePath);
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ManagedFolderRowViewModel.Result))
            ShowResult();
    }

    /// <summary>The summary and the files of the last check of the folder; before the first one the hint to check the server.</summary>
    private void ShowResult()
    {
        var result = _row.Result;
        var onNas = _row.WorkingFoldersOnNas;

        StatusText = _row.StatusText;
        Kind = _row.Kind;
        Detail = _row.Detail.Length > 0 ? _row.Detail : Strings.FolderWindow_NotChecked;
        SkippedText = result is { Skipped: > 0 } ? TextFormat.Format(Strings.FolderWindow_Skipped, result.Skipped) : string.Empty;

        var paths = StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);
        _all = result is null
            ? []
            : result.Files
                .Select(file => new FolderFileRowViewModel(file, onNas, result.ServerChecked))
                .OrderBy(file => file.SortOrder)
                .ThenBy(file => file.RelativePath, paths)
                .ToList();
        OnPropertyChanged(nameof(AllFilesCount));
        ShowFiles();
    }

    /// <summary>The files by the check box Only files with changes; the selection stays on the same file when it is still shown.</summary>
    private void ShowFiles()
    {
        var selected = SelectedFile?.RelativePath;
        Files.Clear();
        foreach (var file in _all.Where(file => !OnlyChanges || file.HasChange))
            Files.Add(file);
        SelectedFile = selected is null
            ? null
            : Files.FirstOrDefault(file => string.Equals(file.RelativePath, selected, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>A file in the window Folder files: its relative path, status, time and size on both sides and the details.</summary>
public sealed class FolderFileRowViewModel
{
    /// <summary>Order of the statuses in the window: what needs the user first, then to download, to upload, deleted, never transferred, unchanged.</summary>
    internal static readonly FolderFileState[] StateOrder =
    [
        FolderFileState.Error, FolderFileState.Conflict, FolderFileState.Locked, FolderFileState.ChangedOnServer, FolderFileState.NewOnServer,
        FolderFileState.NotCompared, FolderFileState.ChangedOnPc, FolderFileState.NewOnPc, FolderFileState.DeletedOnServer,
        FolderFileState.DeletedOnPc, FolderFileState.NotTransferred, FolderFileState.NotChecked, FolderFileState.Unchanged,
    ];

    /// <summary>Not on that side; a symbol, the same in every language.</summary>
    private const string Missing = "–";

    /// <summary>Whether it is there is not known: the server was not read (check on the PC only), or a link is in the way.</summary>
    private const string Unknown = "?";

    /// <param name="serverChecked">The server was read; otherwise its column shows "?".</param>
    public FolderFileRowViewModel(FolderFileResult result, bool workingFoldersOnNas, bool serverChecked)
    {
        ArgumentNullException.ThrowIfNull(result);

        Result = result;
        StatusText = StatusTextOf(result.State, workingFoldersOnNas);
        ServerText = serverChecked && result.InTheWay?.Place != FolderPlace.Server ? FactsText(result.Server) : Unknown;
        PcText = result.InTheWay?.Place != FolderPlace.Pc ? FactsText(result.Pc) : Unknown;
    }

    public FolderFileResult Result { get; }

    /// <summary>"SKLEP\Nabídka 2026-040.pdf"; a character that changes the direction of writing is written out.</summary>
    public string RelativePath => TransferRules.Visible(Result.RelativePath);

    public string StatusText { get; }

    public FileStatusKind Kind => Result.Kind;

    /// <summary>"08.12.2026 14:10 · 52 kB", "–" when the file is not there, or "?" when that is not known.</summary>
    public string ServerText { get; }

    public string PcText { get; }

    public string Detail => Result.Detail;

    /// <summary>Anything else than unchanged (also in use, errors and what is never transferred) counts as a change for the filter of the window.</summary>
    public bool HasChange => Result.State is not (FolderFileState.Unchanged or FolderFileState.NotChecked);

    internal int SortOrder => Array.IndexOf(StateOrder, Result.State);

    /// <summary>Text of the status of a file in a managed folder; the states with "PC" say "NAS" in the temporary mode.</summary>
    public static string StatusTextOf(FolderFileState state, bool workingFoldersOnNas) => state switch
    {
        FolderFileState.Unchanged => Strings.Status_Ok,
        FolderFileState.NewOnServer => Strings.FolderFileStatus_NewOnServer,
        FolderFileState.NewOnPc => workingFoldersOnNas ? Strings.FolderFileStatus_NewOnPc_OnNas : Strings.FolderFileStatus_NewOnPc,
        FolderFileState.ChangedOnServer => Strings.Status_ChangedOnServer,
        FolderFileState.ChangedOnPc => workingFoldersOnNas ? Strings.FolderFileStatus_ChangedOnPc_OnNas : Strings.FolderFileStatus_ChangedOnPc,
        FolderFileState.Conflict => Strings.Status_Conflict,
        FolderFileState.NotCompared => Strings.FolderFileStatus_NotCompared,
        FolderFileState.DeletedOnServer => Strings.FolderFileStatus_DeletedOnServer,
        FolderFileState.DeletedOnPc => workingFoldersOnNas ? Strings.FolderFileStatus_DeletedOnPc_OnNas : Strings.FolderFileStatus_DeletedOnPc,
        FolderFileState.Locked => Strings.Status_Locked,
        FolderFileState.NotChecked => Strings.Status_NotChecked,
        FolderFileState.NotTransferred => Strings.FolderFileStatus_NotTransferred,
        _ => Strings.Status_Error,
    };

    /// <summary>The time of the last change and the size from the listing, e.g. "08.12.2026 14:10 · 52 kB".</summary>
    public static string FactsText(FolderEntry? entry) =>
        entry is null ? Missing : $"{entry.LastWriteTimeUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)} · {SizeText(entry.Length)}";

    /// <summary>Size in kB (rounded up, as Explorer shows it) under 1 MB, otherwise in MB with one decimal.</summary>
    public static string SizeText(long bytes)
    {
        const double Kilobyte = 1024;
        const double Megabyte = 1024 * 1024;

        return bytes < Megabyte
            ? TextFormat.Format(Strings.Size_Kilobytes, (long)Math.Ceiling(bytes / Kilobyte))
            : TextFormat.Format(Strings.Size_Megabytes, (bytes / Megabyte).ToString("0.0", CultureInfo.CurrentCulture));
    }
}
