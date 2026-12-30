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
/// The start while another program holds settings.json or state.json (docs/rozbor_m4c.md, 11, answer 7): the window waits
/// for it, then says so and ends the application. The same at once when a newer StorageFerry saved one of them
/// (docs/rozbor_m5.md, 7). It never goes on with empty data – the next save would overwrite the file.
/// </summary>
public sealed class MainViewModelDataHeldTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeShell _shell = new();
    private readonly List<MainViewModel> _created = [];

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        _ws.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(AppDataStore.SettingsFileName)]
    [InlineData(AppDataStore.StateFileName)]
    public async Task AFileHeldTooLong_EndsTheApplicationAndSavesNothing(string fileName)
    {
        SaveData();
        var path = Path.Combine(_ws.AppData, fileName);
        var before = Snapshot();
        var vm = Create(TimeSpan.FromMilliseconds(100));

        using (HeldFile.Alone(path))
            await vm.InitializeAsync();

        var reason = Record.Exception(() =>
        {
            using (HeldFile.Alone(path))
                File.ReadAllText(path);
        });
        AssertEndedWithoutAChange(vm, TextFormat.Format(Strings.AppData_NotReadable, path, reason!.Message), before);
    }

    /// <summary>The message names the version that runs and where the newer one is; the other file is as good as new.</summary>
    [Theory]
    [InlineData(AppDataStore.SettingsFileName)]
    [InlineData(AppDataStore.StateFileName)]
    public async Task AFileOfANewerVersion_EndsTheApplicationAndSavesNothing(string fileName)
    {
        SaveData();
        var path = Path.Combine(_ws.AppData, fileName);
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"SchemaVersion\": 3", "\"SchemaVersion\": 4", StringComparison.Ordinal));
        var before = Snapshot();
        var vm = Create(TimeSpan.FromSeconds(20));

        await vm.InitializeAsync();

        AssertEndedWithoutAChange(vm, TextFormat.Format(Strings.AppData_NewerVersion, path, "0.4.1", "https://github.com/Bezda86/StorageFerry/releases/"), before);
    }

    /// <summary>
    /// The message is in the dialog and in the log. Until the window closes nothing in it works, and it closes without a
    /// question. A move of the splitter must not replace the baselines of the files with an empty state.
    /// </summary>
    private void AssertEndedWithoutAChange(MainViewModel vm, string message, Dictionary<string, string> before)
    {
        Assert.Equal(new[] { message }, _dialogs.Errors);
        Assert.Equal(1, _shell.Closed);
        Assert.Equal(new[] { message, TextFormat.Format(Strings.Log_AppStarted, vm.VersionText) }, vm.LogEntries.Select(entry => entry.Message));
        Assert.Equal(LogLevel.Error, vm.LogEntries[0].Level);

        Assert.True(vm.IsBusy);
        Assert.False(vm.HasNoFiles);
        Assert.Equal((string.Empty, string.Empty), (vm.NasStatusText, vm.NasLastSyncText));
        Assert.Empty(vm.Rows);
        Assert.All(new[] { vm.OpenSettingsCommand, vm.CheckServerCommand, vm.DownloadCommand, vm.UploadCommand, vm.SyncNasCommand }, command => Assert.False(command.CanExecute(null)));
        vm.LogSplitter.FreeHeight = 600;
        vm.LogSplitter.Drag(-50);
        vm.LogSplitter.EndDrag();
        vm.LogSplitter.Reset();
        Assert.True(vm.ConfirmClose());
        Assert.Empty(_dialogs.Confirmations);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task AFileHeldForAMoment_IsWaitedFor()
    {
        SaveData();
        var vm = Create(TimeSpan.FromSeconds(20));
        var file = HeldFile.Alone(Path.Combine(_ws.AppData, AppDataStore.StateFileName));

        var starting = vm.InitializeAsync();
        await Task.Delay(100, Token);
        Assert.False(starting.IsCompleted);
        Assert.Equal((true, TextFormat.Format(Strings.Main_Busy_WaitingForFile, "state.json")), (vm.IsBusy, vm.BusyText));
        Assert.False(vm.OpenSettingsCommand.CanExecute(null));
        Assert.False(vm.HasNoFiles);
        Assert.Equal((string.Empty, string.Empty), (vm.NasStatusText, vm.NasLastSyncText));
        Assert.True(vm.ConfirmClose());
        file.Dispose();
        await starting;

        Assert.Equal((Strings.Main_NasStatus_NoGroups, Strings.Main_NasLastSync_Never), (vm.NasStatusText, vm.NasLastSyncText));
        Assert.Equal((false, string.Empty), (vm.IsBusy, vm.BusyText));
        Assert.Equal("Seznam", Assert.Single(vm.Files).Name);
        Assert.True(vm.OpenSettingsCommand.CanExecute(null));
        Assert.Empty(_dialogs.Errors);
        Assert.Equal(0, _shell.Closed);
    }

    /// <summary>The user closed the window meanwhile: no message appears without it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheWindowClosedWhileWaiting_SaysNothingMore(bool released)
    {
        SaveData();
        var before = Snapshot();
        var vm = Create(released ? TimeSpan.FromSeconds(20) : TimeSpan.FromMilliseconds(300));
        var file = HeldFile.Alone(Path.Combine(_ws.AppData, AppDataStore.SettingsFileName));

        var starting = vm.InitializeAsync();
        vm.Dispose();
        if (released)
            file.Dispose();
        await starting;
        file.Dispose();

        Assert.Empty(_dialogs.Errors);
        Assert.Equal(0, _shell.Closed);
        Assert.Empty(vm.Rows);
        Assert.Equal(before, Snapshot());
    }

    private void SaveData()
    {
        var store = new AppDataStore(_ws.AppData);
        store.SaveSettings(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", false, "Seznam.ods")));
        store.SaveState(new SyncStateData { LogHeight = 250 });
    }

    private Dictionary<string, string> Snapshot() => Directory.GetFiles(_ws.AppData).ToDictionary(path => path, File.ReadAllText);

    private MainViewModel Create(TimeSpan openTimeout)
    {
        var store = new AppDataStore(_ws.AppData) { OpenTimeout = openTimeout, OpenPause = TimeSpan.FromMilliseconds(20) };
        var vm = new MainViewModel(new AppVersion("0.4.1", "1a2b3c4"), AppLanguage.English, store, new AppLog(null), _dialogs, _shell, new ImmediateDispatcher(), new FakeDriveLookup());
        _created.Add(vm);
        return vm;
    }
}
