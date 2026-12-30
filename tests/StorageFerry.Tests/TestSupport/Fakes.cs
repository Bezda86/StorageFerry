// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Core.Updates;
using StorageFerry.ViewModels;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// Checks of folders without the disk and the network: results by path (default: exists), a check that hangs until the
/// test releases it, and the list of checked paths. <see cref="NewRound"/> counts the rounds of the overview.
/// </summary>
internal sealed class FakeFolderProbe : IDirectoryProbe
{
    private readonly ConcurrentDictionary<string, DirectoryState> _results = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<DirectoryState>> _hanging = new(StringComparer.OrdinalIgnoreCase);
    private int _rounds;

    public DirectoryState Default { get; set; } = DirectoryState.Exists;

    public ConcurrentQueue<string> Checked { get; } = new();

    public int Rounds => _rounds;

    public IDirectoryProbe NewRound()
    {
        Interlocked.Increment(ref _rounds);
        return this;
    }

    public void Set(string path, DirectoryState state) => _results[path] = state;

    /// <summary>The check of the path does not answer until the test sets the result of the returned source.</summary>
    public TaskCompletionSource<DirectoryState> Hang(string path)
    {
        var source = new TaskCompletionSource<DirectoryState>(TaskCreationOptions.RunContinuationsAsynchronously);
        _hanging[path] = source;
        return source;
    }

    public Task<DirectoryState> ProbeAsync(string directory)
    {
        Checked.Enqueue(directory);
        if (_hanging.TryRemove(directory, out var source))
            return source.Task;
        return Task.FromResult(_results.TryGetValue(directory, out var state) ? state : Default);
    }
}

/// <summary>
/// Drives of the tests instead of Windows (docs/rozbor_m1c.md, 3.1): every letter is a fixed disk unless the test makes
/// it a network drive with its UNC path, a remembered network drive that is not connected now, or another type.
/// </summary>
internal sealed class FakeDriveLookup : IDriveLookup
{
    private readonly ConcurrentDictionary<string, DriveType> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string?> _uncPaths = new(StringComparer.OrdinalIgnoreCase);
    private int _uncQueries;

    /// <summary>How many times the UNC path of a drive was asked for.</summary>
    public int UncQueries => _uncQueries;

    /// <summary>Connected network drive, e.g. Network("U", @"\\NAS\Kopie"); null = Windows does not tell its UNC path.</summary>
    public FakeDriveLookup Network(string letter, string? uncPath) => Drive(letter, DriveType.Network, uncPath);

    /// <summary>Remembered network drive that is not connected now: type NoRootDirectory, Windows still tells its UNC path.</summary>
    public FakeDriveLookup Disconnected(string letter, string uncPath) => Drive(letter, DriveType.NoRootDirectory, uncPath);

    /// <summary>A drive of another type without a UNC path, e.g. a disconnected USB disk (NoRootDirectory).</summary>
    public FakeDriveLookup Drive(string letter, DriveType type, string? uncPath = null)
    {
        _types[letter + @":\"] = type;
        _uncPaths[letter + ":"] = uncPath;
        return this;
    }

    public DriveType TypeOf(string root) => _types.TryGetValue(root, out var type) ? type : DriveType.Fixed;

    public string? UncPathOf(string drive)
    {
        Interlocked.Increment(ref _uncQueries);
        return _uncPaths.TryGetValue(drive, out var path) ? path : null;
    }
}

/// <summary>Processes of the tests instead of Windows: only the names the test lists run.</summary>
internal sealed class FakeProcessList(params string[] running) : IProcessList
{
    private readonly HashSet<string> _running = new(running, StringComparer.OrdinalIgnoreCase);

    public bool IsRunning(string processName) => _running.Contains(processName);
}

/// <summary>Services of the window Settings with fakes; the checks of folders start at once (no pause after typing).</summary>
internal sealed class SettingsTestServices
{
    public FakePicker Picker { get; } = new();

    public FakeDialogs Dialogs { get; } = new();

    public FakeFolderProbe Probe { get; } = new();

    /// <summary>Drives of the tests: N: is a network drive of the NAS, the others are fixed disks.</summary>
    public FakeDriveLookup Drives { get; } = new FakeDriveLookup().Network("N", @"\\NAS\Data");

    public TimeSpan RefreshDelay { get; set; } = TimeSpan.Zero;

    /// <summary>The folder the application runs from; default: neither installed nor portable.</summary>
    public ProgramFolder ProgramFolder { get; set; } = ProgramFolder.NotPackaged;

    /// <param name="newRound">Real checks of folders (e.g. ReachabilityCache in TempWorkspace); default: <see cref="Probe"/>.</param>
    public SettingsServices Build(Func<IDirectoryProbe>? newRound = null) => new()
    {
        Picker = Picker,
        Dialogs = Dialogs,
        Ui = new ImmediateDispatcher(),
        NewProbeRound = newRound ?? Probe.NewRound,
        Drives = Drives,
        RefreshDelay = RefreshDelay,
        ProgramFolder = ProgramFolder,
        About = new AboutViewModel(new AppVersion("1.0.0", "1a2b3c4"), new FakeShell()),
    };
}

/// <summary>Dialogs without windows: answers are prepared by the test, the questions are recorded.</summary>
internal sealed class FakeDialogs : IDialogService
{
    public Func<string, string, bool> OnConfirm { get; set; } = (_, _) => true;

    /// <summary>Answer of the window Settings: gets the values and the error it was opened with.</summary>
    public Func<AppSettings, string?, AppSettings?> OnEditSettings { get; set; } = (_, _) => null;

    public List<string> Confirmations { get; } = [];

    public List<string> Errors { get; } = [];

    public List<(AppSettings Settings, string? Error)> SettingsDialogs { get; } = [];

    public List<string> Infos { get; } = [];

    /// <summary>Answer of the window of the download; default: Download selected with the default choice.</summary>
    public Func<DownloadViewModel, bool> OnChooseDownload { get; set; } = window => window.ConfirmCommand.CanExecute(null) && Confirmed(window.ConfirmCommand);

    /// <summary>Answer of the window of the upload; default: Upload selected with the default choice.</summary>
    public Func<UploadConfirmViewModel, bool> OnConfirmUpload { get; set; } = window => window.ConfirmCommand.CanExecute(null) && Confirmed(window.ConfirmCommand);

    public List<DownloadViewModel> DownloadWindows { get; } = [];

    public List<UploadConfirmViewModel> UploadWindows { get; } = [];

    /// <summary>What the test does while the window Folder files is open (it is modal); default: nothing.</summary>
    public Action<ManagedFolderViewModel> OnShowFolderFiles { get; set; } = _ => { };

    public List<ManagedFolderViewModel> FolderWindows { get; } = [];

    public void ShowFolderFiles(ManagedFolderViewModel viewModel)
    {
        FolderWindows.Add(viewModel);
        OnShowFolderFiles(viewModel);
    }

    /// <summary>What the test does while the window What's new is open (it is modal); default: nothing.</summary>
    public Action<WhatsNewViewModel> OnShowWhatsNew { get; set; } = _ => { };

    public List<WhatsNewViewModel> WhatsNewWindows { get; } = [];

    public void ShowWhatsNew(WhatsNewViewModel viewModel)
    {
        WhatsNewWindows.Add(viewModel);
        OnShowWhatsNew(viewModel);
    }

    public bool Confirm(string title, string message)
    {
        Confirmations.Add(message);
        return OnConfirm(title, message);
    }

    public void ShowError(string title, string message) => Errors.Add(message);

    public void ShowInfo(string title, string message) => Infos.Add(message);

    public bool ChooseDownload(DownloadViewModel viewModel)
    {
        DownloadWindows.Add(viewModel);
        return OnChooseDownload(viewModel);
    }

    public bool ConfirmUpload(UploadConfirmViewModel viewModel)
    {
        UploadWindows.Add(viewModel);
        return OnConfirmUpload(viewModel);
    }

    /// <summary>Presses the button (the view model stores the result) and answers like the window: closed with OK.</summary>
    private static bool Confirmed(RelayCommand command)
    {
        command.Execute(null);
        return true;
    }

    /// <summary>The block Updates the window Settings was opened with.</summary>
    public UpdateCheckViewModel? Updates { get; private set; }

    /// <summary>The block About the application the window Settings was opened with.</summary>
    public AboutViewModel? About { get; private set; }

    public AppSettings? EditSettings(AppSettings current, string? error, UpdateCheckViewModel updates, AboutViewModel about)
    {
        SettingsDialogs.Add((current, error));
        Updates = updates;
        About = about;
        return OnEditSettings(current, error);
    }
}

/// <summary>Restart and Explorer without a new process: only recorded.</summary>
internal sealed class FakeShell : IShellService
{
    public int Restarts { get; private set; }

    /// <summary>How many times the application was told to end.</summary>
    public int Closed => ExitCodes.Count;

    public List<int> ExitCodes { get; } = [];

    /// <summary>What happens when the application is told to end; default: nothing.</summary>
    public Action OnClose { get; set; } = () => { };

    /// <summary>Opened folders and selected files, in the order of the calls.</summary>
    public List<string> Opened { get; } = [];

    public void RestartApplication() => Restarts++;

    public void CloseApplication(int exitCode)
    {
        ExitCodes.Add(exitCode);
        OnClose();
    }

    public void OpenFolder(string folderPath) => Opened.Add(folderPath);

    public void SelectFile(string filePath) => Opened.Add(filePath);

    /// <summary>How many times the page of the source code was opened.</summary>
    public int SourceCodeOpened { get; private set; }

    public void OpenSourceCode() => SourceCodeOpened++;
}

/// <summary>In the tests there is no window: the action runs at once (locked, because events may come from any thread).</summary>
internal sealed class ImmediateDispatcher : IUiDispatcher
{
    private readonly Lock _sync = new();

    /// <summary>Something posted is just running – what the real dispatcher does on the thread of the window.</summary>
    public bool IsRunning { get; private set; }

    public void Post(Action action)
    {
        lock (_sync)
        {
            var before = IsRunning;
            IsRunning = true;
            try
            {
                action();
            }
            finally
            {
                IsRunning = before;
            }
        }
    }
}

/// <summary>Dialogs of Windows for files and folders: answers prepared by the test, calls recorded.</summary>
internal sealed class FakePicker : IPickerService
{
    public Queue<IReadOnlyList<string>?> FileAnswers { get; } = new();

    public Queue<string?> FolderAnswers { get; } = new();

    public List<(string Title, string? InitialDirectory)> Calls { get; } = [];

    public IReadOnlyList<string>? PickFiles(string title, string? initialDirectory, bool multiselect)
    {
        Calls.Add((title, initialDirectory));
        return FileAnswers.Count > 0 ? FileAnswers.Dequeue() : null;
    }

    public string? PickFolder(string title, string? initialDirectory)
    {
        Calls.Add((title, initialDirectory));
        return FolderAnswers.Count > 0 ? FolderAnswers.Dequeue() : null;
    }
}
