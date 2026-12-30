// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// The main window with one group on a simulated server, PC and NAS, for the tests of the block PC and NAS: the data only
/// in a temporary folder (CLAUDE.md, rule 8), the clock stands until the test moves it and the saves on the PC come from
/// the test (<see cref="Watchers"/>).
/// </summary>
public abstract class NasWindowTests : IDisposable
{
    /// <summary>A NAS that does not exist; the tests answer for it.</summary>
    private protected const string NasOff = @"\\NAS\Prace";
    private protected static readonly DateTime Saved = new(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc);
    private protected static readonly DateTimeOffset Now = new(2026, 12, 13, 14, 20, 0, TimeSpan.FromHours(1));

    private readonly List<MainViewModel> _created = [];

    private protected NasWindowTests() => Watchers = new FakeFolderWatchers(Ws);

    private protected TempWorkspace Ws { get; } = new();

    private protected FakeDialogs Dialogs { get; } = new();

    private protected FakeShell Shell { get; } = new();

    private protected FakeDriveLookup Drives { get; } = new();

    private protected ImmediateDispatcher Ui { get; } = new();

    private protected ManualClock Clock { get; } = new(Now);

    private protected FakeFolderWatchers Watchers { get; }

    /// <summary>What happens at a point of the synchronization to the NAS; nothing by default.</summary>
    private protected Action<OperationPoint, string>? OnNasPoint { get; set; }

    /// <summary>What happens at a point of a download or an upload; nothing by default.</summary>
    private protected Action<OperationPoint, string>? OnServerPoint { get; set; }

    private protected AppDataStore Store => new(Ws.AppData);

    private protected FolderGroup Group { get; set; } = null!;

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        Ws.Dispose();
        GC.SuppressFinalize(this);
    }

    private protected string Server(string name) => Path.Combine(Group.ServerRoot, name);

    private protected string Pc(params string[] parts) => Path.Combine([Group.PcRoot, .. parts]);

    private protected string Nas(params string[] parts) => Path.Combine([Group.NasRoot, .. parts]);

    private protected static string Format(string text, params object?[] arguments) => TextFormat.Format(text, arguments);

    private protected static string Local(DateTimeOffset time, string format = "g") => time.ToLocalTime().ToString(format, CultureInfo.CurrentCulture);

    /// <summary>A group with a root folder on the NAS in settings.json; the first files are downloaded with their baselines.</summary>
    private protected AppSettings SaveGroup(int downloaded, params string[] files)
    {
        Group = Ws.CreateGroup("UKÁZKA 1", true, files);
        var settings = TempWorkspace.CreateSettings(Group);
        Store.SaveSettings(settings);
        var state = new SyncStateData();
        foreach (var file in Group.Files.Take(downloaded))
            Baselines.Download(Group, file, state);
        Store.SaveState(state);
        return settings;
    }

    private protected NasSyncService NasService(Func<string, bool>? exists = null) => new()
    {
        ProbeTimeout = TimeSpan.FromSeconds(5),
        ReadTimeout = TimeSpan.FromSeconds(5),
        RenamePause = TimeSpan.FromMilliseconds(10),
        Clock = Clock,
        NewRound = exists is null ? timeout => new ReachabilityCache(timeout) : timeout => new ReachabilityCache(timeout, exists),
        Checkpoint = (point, path) => OnNasPoint?.Invoke(point, path),
    };

    /// <summary>The check of a NAS that does not answer; everything else is on the disk of the workspace.</summary>
    private protected static bool ExistsExceptNas(string path) => !path.StartsWith(NasOff, StringComparison.OrdinalIgnoreCase) && Directory.Exists(path);

    private protected ServerSyncService ServerService(Func<string, bool>? exists = null) => new()
    {
        Processes = new FakeProcessList(),
        ProbeTimeout = TimeSpan.FromSeconds(5),
        ReadTimeout = TimeSpan.FromSeconds(5),
        FinalCheckGap = TimeSpan.Zero,
        RenamePause = TimeSpan.FromMilliseconds(20),
        LocalTempFolder = Path.Combine(Ws.Root, "localtemp"),
        NewRound = exists is null ? timeout => new ReachabilityCache(timeout) : timeout => new ReachabilityCache(timeout, exists),
        Checkpoint = (point, path) => OnServerPoint?.Invoke(point, path),
    };

    private protected async Task<MainViewModel> CreateAndInitializeAsync(NasSyncService? nas = null, ServerSyncService? server = null, UpdateService? updates = null, string version = "0.4.0")
    {
        var watcher = new ChangeWatcher(Clock) { NewWatcher = Watchers.Create };
        var vm = new MainViewModel(new AppVersion(version, "1a2b3c4"), AppLanguage.English, Store, new AppLog(Store.LogPath), Dialogs, Shell, Ui, Drives, server ?? ServerService(), nas ?? NasService(), watcher, updates: updates);
        _created.Add(vm);
        await vm.InitializeAsync();
        return vm;
    }

    /// <summary>Waits for an operation that runs beside the test; with a limit, so a mistake does not stop all tests.</summary>
    private protected static Task EndOf(Task task) => task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    private protected static bool IsSet(ManualResetEventSlim signal) => signal.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    /// <summary>log.txt has an error with the text and with the place it came from (docs/bezpecnost.md, finding 10).</summary>
    private protected void AssertInLogFile(string error, string place) =>
        Assert.Contains(File.ReadAllLines(Store.LogPath), line =>
            line.Contains(" ERROR ", StringComparison.Ordinal) && line.Contains(error, StringComparison.Ordinal) && line.Contains(place, StringComparison.Ordinal));

    /// <summary>The lines of the log in the window from the oldest, without the first <paramref name="skip"/>.</summary>
    private protected static List<string> Log(MainViewModel vm, int skip = 0) => vm.LogEntries.Reverse().Skip(skip).Select(entry => entry.Message).ToList();
}
