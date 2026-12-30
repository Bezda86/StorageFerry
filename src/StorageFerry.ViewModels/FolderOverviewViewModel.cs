// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>State of a folder in the overview of the window Settings.</summary>
public enum FolderState
{
    /// <summary>The root folder is empty or not a full path (or the name of the folder is not valid).</summary>
    NotSet,

    /// <summary>The answer has not come yet.</summary>
    Checking,

    Exists,

    /// <summary>The root of the path answered, the folder is not there.</summary>
    Missing,

    /// <summary>No answer within the time limit.</summary>
    Unavailable,

    /// <summary>The NAS as a mirror in the temporary mode (docs/rozbor_m1c.md, 4.2): not used, not checked.</summary>
    NotUsed,
}

/// <summary>
/// Rows of folders of an overview in the window Settings and their checks: full paths and whether the folders exist.
/// The checks run on the thread pool with a time limit and the window never waits for them (CLAUDE.md, rule 6); their
/// results come back through <see cref="IUiDispatcher"/>. A result of an older check (another group or path in the
/// meantime) is dropped. Nothing is created – an overview only looks.
/// </summary>
public abstract class FolderRowsCheck : IDisposable
{
    private readonly SettingsServices _services;
    private readonly Lock _sync = new();
    private readonly List<Task> _running = [];
    private CancellationTokenSource? _delay;
    private bool _workingOnNas;
    private bool _disposed;

    private protected FolderRowsCheck(SettingsServices services) => _services = services;

    /// <summary>All rows in the order of the table: server, PC, NAS.</summary>
    public abstract IReadOnlyList<FolderRowViewModel> Rows { get; }

    /// <summary>
    /// Temporary mode on or off: the working folders (place PC) are shown on the NAS. The paths follow with the next
    /// Show, which the window Settings calls right after.
    /// </summary>
    internal void SetWorkingOnNas(bool workingOnNas)
    {
        _workingOnNas = workingOnNas;
        foreach (var row in Rows)
            row.SetWorkingOnNas(workingOnNas);
    }

    /// <summary>Checks all folders again, e.g. after the VPN was connected.</summary>
    public void Refresh()
    {
        if (_disposed)
            return;

        foreach (var row in Rows.Where(row => row.Path is not null))
            row.Reset(row.Path);
        CheckNow();
    }

    /// <summary>Stops waiting for the results; a check that Windows has already started finishes by itself and changes nothing.</summary>
    public void Dispose()
    {
        _disposed = true;
        _delay?.Cancel();
    }

    /// <summary>For the tests: waits until no check or pause runs any more.</summary>
    internal async Task WhenCheckedAsync()
    {
        while (true)
        {
            Task[] running;
            lock (_sync)
                running = _running.Where(task => !task.IsCompleted).ToArray();

            if (running.Length == 0)
                return;
            await Task.WhenAll(running).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Shows the paths of the rows. New paths (another group or folder) are checked at once; a changed root folder or
    /// name only after a short pause in typing (<see cref="SettingsServices.RefreshDelay"/>), and only the rows whose
    /// path changed. In the temporary mode the rows of the NAS as a mirror get no path, so they are neither shown nor checked.
    /// </summary>
    private protected void ShowPaths(Func<FolderRowViewModel, string?> pathOf, bool immediately)
    {
        if (_disposed)
            return;

        foreach (var row in Rows)
        {
            var path = _workingOnNas && row.Place == FolderPlace.Nas ? null : pathOf(row);
            if (immediately || !string.Equals(path, row.Path, StringComparison.Ordinal))
                row.Reset(path);
        }

        if (immediately)
            CheckNow();
        else
            CheckLater();
    }

    private void CheckLater()
    {
        _delay?.Cancel();
        if (!Rows.Any(row => row.IsWaiting))
            return;

        if (_services.RefreshDelay <= TimeSpan.Zero)
        {
            CheckNow();
            return;
        }

        var delay = new CancellationTokenSource();
        _delay = delay;
        Track(CheckAfterDelayAsync(delay.Token));
    }

    private async Task CheckAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(_services.RefreshDelay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _services.Ui.Post(() =>
        {
            if (!cancellationToken.IsCancellationRequested)
                CheckNow();
        });
    }

    /// <summary>Starts one round of checks (the root of each path is checked once) for the rows that wait for it.</summary>
    private void CheckNow()
    {
        _delay?.Cancel();
        if (_disposed)
            return;

        var waiting = Rows.Where(row => row.IsWaiting).ToList();
        if (waiting.Count == 0)
            return;

        var round = _services.NewProbeRound();
        foreach (var row in waiting)
        {
            var version = row.MarkChecked();
            Track(CheckAsync(round, row, row.Path!, version));
        }
    }

    private async Task CheckAsync(IDirectoryProbe round, FolderRowViewModel row, string path, int version)
    {
        DirectoryState state;
        try
        {
            state = await Task.Run(() => round.ProbeAsync(path)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Whatever went wrong, the folder could not be checked: the user can try again.
            state = DirectoryState.Unavailable;
        }

        _services.Ui.Post(() =>
        {
            if (!_disposed)
                row.SetResult(version, state);
        });
    }

    private void Track(Task task)
    {
        lock (_sync)
        {
            _running.RemoveAll(running => running.IsCompleted);
            _running.Add(task);
        }
    }
}

/// <summary>
/// Overview of all folders of the selected group in the window Settings (docs/rozbor_m1b.md, 5.4). In the temporary mode
/// (docs/rozbor_m1c.md, 4.2) the working folders (place PC) are shown on the NAS and the rows of the NAS as a mirror are
/// not checked; the row <see cref="NasMirror"/> stands for them.
/// </summary>
public sealed class FolderOverviewViewModel : FolderRowsCheck
{
    private readonly IReadOnlyList<FolderRowViewModel> _rows;

    internal FolderOverviewViewModel(SettingsServices services, bool workingOnNas)
        : base(services)
    {
        ServerMain = new FolderRowViewModel(FolderPlace.Server, FolderKind.ServerMain, isFirstOfPlace: true);
        ServerBackup = new FolderRowViewModel(FolderPlace.Server, FolderKind.ServerBackup, isFirstOfPlace: false);
        PcRoot = new FolderRowViewModel(FolderPlace.Pc, FolderKind.Root, isFirstOfPlace: true);
        PcCurrent = new FolderRowViewModel(FolderPlace.Pc, FolderKind.Current, isFirstOfPlace: false);
        PcWorking = new FolderRowViewModel(FolderPlace.Pc, FolderKind.Working, isFirstOfPlace: false);
        PcBackup = new FolderRowViewModel(FolderPlace.Pc, FolderKind.Backup, isFirstOfPlace: false);
        PcArchive = new FolderRowViewModel(FolderPlace.Pc, FolderKind.Archive, isFirstOfPlace: false);
        NasRoot = new FolderRowViewModel(FolderPlace.Nas, FolderKind.Root, isFirstOfPlace: true);
        NasCurrent = new FolderRowViewModel(FolderPlace.Nas, FolderKind.Current, isFirstOfPlace: false);
        NasWorking = new FolderRowViewModel(FolderPlace.Nas, FolderKind.Working, isFirstOfPlace: false);
        NasBackup = new FolderRowViewModel(FolderPlace.Nas, FolderKind.Backup, isFirstOfPlace: false);
        NasArchive = new FolderRowViewModel(FolderPlace.Nas, FolderKind.Archive, isFirstOfPlace: false);

        _rows = [ServerMain, ServerBackup, PcRoot, PcCurrent, PcWorking, PcBackup, PcArchive, NasRoot, NasCurrent, NasWorking, NasBackup, NasArchive];

        NasMirror = new FolderRowViewModel(FolderPlace.Nas, FolderKind.Root, isFirstOfPlace: false, Strings.Folder_NasMirror);
        NasMirror.SetNotUsed();
        SetWorkingOnNas(workingOnNas);
    }

    /// <summary>All rows in the order of the table: server, PC, NAS.</summary>
    public override IReadOnlyList<FolderRowViewModel> Rows => _rows;

    /// <summary>The row Mirror of the temporary mode: the root folder on the NAS as a mirror, which is not used (never checked).</summary>
    public FolderRowViewModel NasMirror { get; }

    public FolderRowViewModel ServerMain { get; }

    public FolderRowViewModel ServerBackup { get; }

    public FolderRowViewModel PcRoot { get; }

    public FolderRowViewModel PcCurrent { get; }

    public FolderRowViewModel PcWorking { get; }

    public FolderRowViewModel PcBackup { get; }

    public FolderRowViewModel PcArchive { get; }

    public FolderRowViewModel NasRoot { get; }

    public FolderRowViewModel NasCurrent { get; }

    public FolderRowViewModel NasWorking { get; }

    public FolderRowViewModel NasBackup { get; }

    public FolderRowViewModel NasArchive { get; }

    /// <summary>Shows the folders of the group (null = no group selected).</summary>
    internal void Show(FolderGroup? group, FolderNames names, bool immediately)
    {
        var folders = group is null ? null : GroupFolders.For(group, names);
        ShowPaths(row => folders?.PathOf(row.Place, row.Kind), immediately);
    }
}

/// <summary>
/// Overview of the managed folder selected on the tab Managed folders (docs/rozbor_m3b.md, 3.4): the folder on the
/// server, on the PC and on the NAS with full paths and whether it exists. In the temporary mode the folder lies in the
/// root folder of the working folders on the NAS (the row of the place PC, shown as NAS) and the row of the NAS as
/// a mirror is hidden. A missing folder on the server gets the tooltip that StorageFerry never creates it there.
/// </summary>
public sealed class ManagedFolderOverviewViewModel : FolderRowsCheck
{
    private readonly IReadOnlyList<FolderRowViewModel> _rows;

    internal ManagedFolderOverviewViewModel(SettingsServices services, bool workingOnNas)
        : base(services)
    {
        Server = new FolderRowViewModel(FolderPlace.Server, FolderKind.ServerMain, isFirstOfPlace: true,
            missingToolTip: Strings.Settings_ManagedFolderMissing_ToolTip);
        Pc = new FolderRowViewModel(FolderPlace.Pc, FolderKind.Root, isFirstOfPlace: true);
        Nas = new FolderRowViewModel(FolderPlace.Nas, FolderKind.Root, isFirstOfPlace: true);
        _rows = [Server, Pc, Nas];
        SetWorkingOnNas(workingOnNas);
    }

    public override IReadOnlyList<FolderRowViewModel> Rows => _rows;

    public FolderRowViewModel Server { get; }

    /// <summary>The folder in the root folder on the PC; in the temporary mode on the NAS.</summary>
    public FolderRowViewModel Pc { get; }

    /// <summary>The folder in the root folder on the NAS as a mirror; hidden in the temporary mode.</summary>
    public FolderRowViewModel Nas { get; }

    /// <summary>Shows the managed folder of the group (null = no group or no folder selected).</summary>
    internal void Show(FolderGroup? group, FolderNames names, string? folderName, bool immediately)
    {
        var folders = group is null || folderName is null ? null : GroupFolders.For(group, names);
        ShowPaths(row => folders?.ManagedFolderPath(row.Place, folderName!), immediately);
    }
}

/// <summary>One folder in the overview: place, folder, full path and state with its badge and tooltip.</summary>
public sealed class FolderRowViewModel : ViewModelBase
{
    private readonly bool _isFirstOfPlace;
    private readonly string? _missingToolTip;
    private string? _path;
    private FolderState _state = FolderState.NotSet;
    private bool _workingOnNas;
    private int _version;
    private int _checkedVersion = -1;

    /// <param name="folderText">Name of the folder when it is not the name of its kind (the row Mirror).</param>
    /// <param name="missingToolTip">Tooltip of the state missing instead of the one of the kind (a managed folder on the server).</param>
    internal FolderRowViewModel(FolderPlace place, FolderKind kind, bool isFirstOfPlace, string? folderText = null, string? missingToolTip = null)
    {
        Place = place;
        Kind = kind;
        _isFirstOfPlace = isFirstOfPlace;
        _missingToolTip = missingToolTip;
        FolderText = folderText ?? FolderTexts.Folder(kind);
    }

    public FolderPlace Place { get; }

    public FolderKind Kind { get; }

    /// <summary>Where the user finds the folder: the working folders (place PC) are on the NAS in the temporary mode.</summary>
    public FolderPlace ShownPlace => Place == FolderPlace.Pc && _workingOnNas ? FolderPlace.Nas : Place;

    /// <summary>The place (Server, PC, NAS) at the first folder of the place, otherwise empty.</summary>
    public string PlaceText => _isFirstOfPlace ? FolderTexts.Place(ShownPlace) : string.Empty;

    public string FolderText { get; }

    /// <summary>Full path; null when it cannot be derived (state not set).</summary>
    public string? Path
    {
        get => _path;
        private set => SetProperty(ref _path, value);
    }

    public FolderState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(StateToolTip));
            }
        }
    }

    public string StateText => State switch
    {
        FolderState.Checking => Strings.Folder_State_Checking,
        FolderState.Exists => Strings.Folder_State_Exists,
        FolderState.Missing => Strings.Folder_State_Missing,
        FolderState.Unavailable => Strings.Folder_State_Unavailable,
        FolderState.NotUsed => Strings.Folder_State_NotUsed,
        _ => Strings.Folder_State_NotSet,
    };

    /// <summary>
    /// Why a folder is missing, unavailable or not used, and that the NAS is optional; null when there is nothing to say.
    /// An unavailable working folder in the temporary mode gets the tooltip of the NAS.
    /// </summary>
    public string? StateToolTip => State switch
    {
        FolderState.Missing when _missingToolTip is not null => _missingToolTip,
        FolderState.Missing when Kind == FolderKind.ServerMain => Strings.Settings_ServerMainMissing_ToolTip,
        FolderState.Unavailable => TextFormat.Format(
            ShownPlace switch
            {
                FolderPlace.Server => Strings.Settings_ServerUnavailable_ToolTip,
                FolderPlace.Nas => Strings.Settings_NasUnavailable_ToolTip,
                _ => Strings.Settings_PcUnavailable_ToolTip,
            },
            (int)ReachabilityCache.DefaultTimeout.TotalSeconds),
        FolderState.NotUsed => Strings.Settings_NasMirror_ToolTip,
        FolderState.NotSet when Place == FolderPlace.Nas => Strings.Settings_NasRoot_ToolTip,
        _ => null,
    };

    /// <summary>Waits for a check: its path is known and the check of its current version has not started yet.</summary>
    internal bool IsWaiting => State == FolderState.Checking && _checkedVersion != _version;

    /// <summary>Temporary mode on or off: the place and the tooltip of the working folders follow.</summary>
    internal void SetWorkingOnNas(bool workingOnNas)
    {
        if (_workingOnNas == workingOnNas)
            return;

        _workingOnNas = workingOnNas;
        OnPropertyChanged(nameof(ShownPlace));
        OnPropertyChanged(nameof(PlaceText));
        OnPropertyChanged(nameof(StateToolTip));
    }

    /// <summary>The row Mirror of the temporary mode: not used, never checked.</summary>
    internal void SetNotUsed()
    {
        _version++;
        Path = null;
        State = FolderState.NotUsed;
    }

    /// <summary>New path (or the same one checked again): the state is "checking…", or "not set" without a path.</summary>
    internal void Reset(string? path)
    {
        _version++;
        Path = path;
        State = path is null ? FolderState.NotSet : FolderState.Checking;
    }

    /// <summary>The check of the current version starts; returns the version its result belongs to.</summary>
    internal int MarkChecked() => _checkedVersion = _version;

    /// <summary>Result of a check; a result of an older version (another path in the meantime) is dropped.</summary>
    internal void SetResult(int version, DirectoryState state)
    {
        if (version != _version)
            return;

        State = state switch
        {
            DirectoryState.Exists => FolderState.Exists,
            DirectoryState.Missing => FolderState.Missing,
            _ => FolderState.Unavailable,
        };
    }
}
