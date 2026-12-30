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
/// The height of the log set by the splitter (docs/plan.md, M3c) in state.json: saved when the splitter is let go and
/// after a double-click, used again after a restart, and never saved while a download or an upload saves the state from
/// another thread (CLAUDE.md, rule 7). The limits are in LogSplitterViewModelTests. Data only in a temporary folder.
/// </summary>
public sealed class MainViewModelLogHeightTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly FakeDialogs _dialogs = new();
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

    private string StateJson => File.ReadAllText(Store.StatePath);

    private double? SavedHeight => Store.LoadState(out _).LogHeight;

    /// <summary>A group with one downloaded file: settings.json and state.json with its baseline and the height.</summary>
    private FolderGroup SaveGroup(double? logHeight = null)
    {
        var group = _ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods");
        Store.SaveSettings(TempWorkspace.CreateSettings(group));
        var state = new SyncStateData { LogHeight = logHeight };
        Baselines.Download(group, group.Files[0], state);
        Store.SaveState(state);
        return group;
    }

    private ServerSyncService Service(Action<OperationPoint, string>? checkpoint = null, Func<string, bool>? exists = null) => new()
    {
        Reader = new FileSystemCheckReader(),
        Processes = new FakeProcessList(),
        ProbeTimeout = TimeSpan.FromSeconds(20),
        ReadTimeout = TimeSpan.FromSeconds(5),
        FinalCheckGap = TimeSpan.Zero,
        RenamePause = TimeSpan.FromMilliseconds(20),
        LocalTempFolder = Path.Combine(_ws.Root, "localtemp"),
        NewRound = exists is null ? timeout => new ReachabilityCache(timeout) : timeout => new ReachabilityCache(timeout, exists),
        Checkpoint = checkpoint,
    };

    private MainViewModel Create(ServerSyncService? server = null)
    {
        var vm = new MainViewModel(new AppVersion("0.3.2", "1a2b3c4"), AppLanguage.English, Store, new AppLog(null), _dialogs, new FakeShell(), new ImmediateDispatcher(), new FakeDriveLookup(), server ?? Service());
        _created.Add(vm);
        return vm;
    }

    /// <summary>The application starts, with the height of the window the list and the log share.</summary>
    private async Task<MainViewModel> StartAsync(ServerSyncService? server = null)
    {
        var vm = Create(server);
        vm.LogSplitter.FreeHeight = 600;
        await vm.InitializeAsync();
        return vm;
    }

    /// <summary>The mouse takes the splitter, moves it and lets it go.</summary>
    private static void Drag(MainViewModel vm, double verticalChange)
    {
        vm.LogSplitter.Drag(verticalChange);
        vm.LogSplitter.EndDrag();
    }

    [Fact]
    public async Task WithoutAState_TheLogHas190_AndNothingIsSaved()
    {
        var vm = await StartAsync();

        Assert.Equal(190, vm.LogSplitter.LogHeight);
        Assert.False(File.Exists(Store.StatePath));
    }

    /// <summary>state.json as 0.3.1 wrote it, without the height: 190, and the file stays as it is.</summary>
    [Fact]
    public async Task OlderStateWithoutTheHeight_TheLogHas190()
    {
        SaveGroup();
        var older = string.Join("\n", StateJson.ReplaceLineEndings("\n").Split('\n').Where(line => !line.Contains("\"LogHeight\"", StringComparison.Ordinal)));
        File.WriteAllText(Store.StatePath, older);

        var vm = await StartAsync();

        Assert.Equal(190, vm.LogSplitter.LogHeight);
        Assert.Equal(older, StateJson);
        Assert.Equal(new[] { "settings.json", "state.json" }, Directory.GetFiles(_ws.AppData).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(vm.LogEntries, entry => entry.Level is LogLevel.Warning or LogLevel.Error);
    }

    [Fact]
    public async Task LettingTheSplitterGo_SavesTheHeightForTheNextStart()
    {
        var group = SaveGroup();
        var vm = await StartAsync();
        var before = StateJson;

        vm.LogSplitter.Drag(-40);
        vm.LogSplitter.Drag(-20);
        Assert.Equal(before, StateJson);

        vm.LogSplitter.EndDrag();
        Assert.Equal(250, SavedHeight);
        Assert.True(Store.LoadState(out _).Find(group.Files[0].Id)!.HasBase);

        var restarted = await StartAsync();
        Assert.Equal(250, restarted.LogSplitter.LogHeight);
    }

    [Fact]
    public async Task DoubleClick_SavesTheDefaultHeightForTheNextStart()
    {
        SaveGroup(logHeight: 320);
        var vm = await StartAsync();
        Assert.Equal(320, vm.LogSplitter.LogHeight);

        vm.LogSplitter.Reset();

        Assert.Equal(190, vm.LogSplitter.LogHeight);
        Assert.Null(SavedHeight);
        var restarted = await StartAsync();
        Assert.Equal(190, restarted.LogSplitter.LogHeight);
    }

    /// <summary>In a low window the log gives way, but the saved height is the one the user set.</summary>
    [Fact]
    public async Task LowWindow_DoesNotChangeTheSavedHeight()
    {
        SaveGroup(logHeight: 320);
        var vm = await StartAsync();

        vm.LogSplitter.FreeHeight = 380;
        Assert.Equal(150, vm.LogSplitter.LogHeight);
        Drag(vm, -30);

        Assert.Equal(320, SavedHeight);
    }

    [Fact]
    public async Task ClickWithoutAMove_SavesNothing()
    {
        SaveGroup();
        var vm = await StartAsync();
        File.Delete(Store.StatePath);

        vm.LogSplitter.EndDrag();
        vm.LogSplitter.Reset();

        Assert.False(File.Exists(Store.StatePath));
    }

    /// <summary>
    /// At every step of a download and of an upload (they save state.json from the thread pool) the user drags the
    /// splitter: the file does not change by it, and the last save of the operation takes the height.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DuringAnOperationThatSavesTheState_TheHeightWaitsForItsLastSave(bool upload)
    {
        var group = SaveGroup();
        var changed = Path.Combine(upload ? Path.Combine(group.PcRoot, "Working") : group.ServerRoot, "Seznam.ods");
        TempWorkspace.WriteFile(changed, "nová verze", DateTime.UtcNow);
        MainViewModel? vm = null;
        var steps = 0;
        var written = 0;
        vm = await StartAsync(Service(checkpoint: (_, _) =>
        {
            var before = StateJson;
            Drag(vm!, -1);
            steps++;
            if (StateJson != before)
                written++;
        }));

        await (upload ? vm.UploadCommand : vm.DownloadCommand).ExecuteAsync();

        Assert.True(steps > 3, $"The operation went through {steps} steps.");
        Assert.Equal(0, written);
        Assert.Equal(190 + steps, vm.LogSplitter.LogHeight);
        Assert.Equal(190 + steps, SavedHeight);
        Assert.Equal(FileOps.ComputeHash(changed), Store.LoadState(out _).Find(group.Files[0].Id)!.BaseHash);

        // After the operation the splitter saves at once again.
        Drag(vm, steps);
        Assert.Equal(190, SavedHeight);
    }

    /// <summary>The same while the window of the download is open, also when the user cancels it.</summary>
    [Fact]
    public async Task CancelledDownload_StillSavesTheHeight()
    {
        SaveGroup();
        var vm = await StartAsync();
        string? before = null;
        string? after = null;
        _dialogs.OnChooseDownload = _ =>
        {
            before = StateJson;
            Drag(vm, 50);
            after = StateJson;
            return false;
        };

        await vm.DownloadCommand.ExecuteAsync();

        Assert.NotNull(before);
        Assert.Equal(before, after);
        Assert.Equal(140, SavedHeight);
    }

    /// <summary>The check only reads the state and never saves it, so the height does not wait for it.</summary>
    [Fact]
    public async Task DuringACheck_TheHeightIsSavedAtOnce()
    {
        var group = SaveGroup();
        var vm = await StartAsync(Service(exists: _hanging.Under(group.ServerRoot)));
        var check = vm.CheckServerCommand.ExecuteAsync();
        Assert.True(vm.IsBusy);

        Drag(vm, -25);

        Assert.True(vm.IsBusy);
        Assert.Equal(215, SavedHeight);
        _hanging.Release();
        await check;
        Assert.Equal(215, SavedHeight);
    }

    [Fact]
    public async Task SavingTheSettings_KeepsTheHeight()
    {
        SaveGroup();
        var vm = await StartAsync();
        Drag(vm, -25);
        _dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.AutoSyncDelayMinutes = 12;
            return edited;
        };

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Equal(12, Store.LoadSettings(out _).AutoSyncDelayMinutes);
        Assert.Equal(215, vm.LogSplitter.LogHeight);
        Assert.Equal(215, SavedHeight);
    }

    [Fact]
    public async Task SaveThatFails_IsLoggedAndTheLogKeepsItsHeight()
    {
        SaveGroup();
        var vm = await StartAsync();

        using (new FileStream(Store.StatePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Drag(vm, -25);

        Assert.Equal(215, vm.LogSplitter.LogHeight);
        Assert.Equal(LogLevel.Error, vm.LogEntries[0].Level);
        Assert.StartsWith(TextFormat.Format(Strings.Log_StateSaveFailed, string.Empty), vm.LogEntries[0].Message, StringComparison.Ordinal);
        Assert.Null(SavedHeight);
    }
}
