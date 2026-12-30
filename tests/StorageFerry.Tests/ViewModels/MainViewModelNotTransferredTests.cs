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
/// Files that are never transferred in the main window and in the windows of the folder, the download and the upload
/// (docs/rozbor_m4c.md, 2.3): one warning per folder and run, the number in the details, the reason next to the file and
/// the character that changes the direction of writing written out. Data only in a temporary folder (CLAUDE.md, rule 8).
/// </summary>
public sealed class MainViewModelNotTransferredTests : IDisposable
{
    private const string Hidden = "Výkres\u202Efdp.txt";
    private const string HiddenShown = "Výkres[U+202E]fdp.txt";

    private readonly FolderFixture _fx = new("Programy");
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeShell _shell = new();
    private readonly List<MainViewModel> _created = [];

    public MainViewModelNotTransferredTests()
    {
        _fx.Synced("Román A1.jpg", "A1");
        _fx.OnServer("nastroj.exe", "text");
        _fx.OnServer(Hidden, "text");
    }

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        _fx.Dispose();
    }

    private async Task<MainViewModel> StartAsync()
    {
        var store = new AppDataStore(_fx.Ws.AppData);
        store.SaveSettings(_fx.Settings);
        store.SaveState(_fx.State);
        var vm = new MainViewModel(new AppVersion("0.4.1", "1a2b3c4"), AppLanguage.English, store, new AppLog(null), _dialogs, _shell, new ImmediateDispatcher(), new FakeDriveLookup(), _fx.OperationService());
        _created.Add(vm);
        await vm.InitializeAsync();
        return vm;
    }

    private static List<string> Problems(MainViewModel vm) =>
        vm.LogEntries.Reverse().Where(entry => entry.Level is LogLevel.Warning or LogLevel.Error).Select(entry => entry.Message).ToList();

    private static string Line(params string[] names) =>
        TextFormat.Format(Strings.Log_FolderNotTransferred, "Programy", names.Length, string.Join(", ", names));

    [Fact]
    public async Task CheckServer_WarnsOnceWithTheNames_AndAgainWhenTheyChange()
    {
        _fx.OnPc("spustit.cmd", "text");
        var vm = await StartAsync();
        Assert.Empty(Problems(vm));

        await vm.CheckServerCommand.ExecuteAsync();
        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal([Line("nastroj.exe", "spustit.cmd", HiddenShown)], Problems(vm));
        var row = Assert.Single(vm.ManagedFolders);
        Assert.Equal((Strings.Status_Ok, FileStatusKind.Ok), (row.StatusText, row.Kind));
        Assert.Equal(TextFormat.Format(Strings.FolderDetails_Files, 4) + " · " + TextFormat.Format(Strings.FolderDetails_NotTransferred, 3), row.Detail);
        Assert.Contains(TextFormat.Format(Strings.Log_CheckSummaryItem, Strings.FolderFileStatus_NotTransferred, 3), row.DetailToolTip, StringComparison.Ordinal);

        _fx.OnServer("skript.vbs", "text");
        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal([Line("nastroj.exe", "spustit.cmd", HiddenShown), Line("nastroj.exe", "skript.vbs", "spustit.cmd", HiddenShown)], Problems(vm));
    }

    [Fact]
    public async Task FolderFiles_ShowThemWithTheReason_AndOpenThemByTheirRealName()
    {
        var vm = await StartAsync();
        await vm.CheckServerCommand.ExecuteAsync();
        var opened = new List<(FolderPlace, string?)>();
        using var window = new ManagedFolderViewModel(vm.ManagedFolders[0], (place, path) =>
        {
            opened.Add((place, path));
            return Task.CompletedTask;
        });

        Assert.Equal(["nastroj.exe", HiddenShown], window.Files.Select(file => file.RelativePath));
        Assert.All(window.Files, file => Assert.Equal((Strings.FolderFileStatus_NotTransferred, FileStatusKind.Neutral), (file.StatusText, file.Kind)));
        Assert.Equal([TextFormat.Format(Strings.FolderFile_BlockedType, ".exe"), TextFormat.Format(Strings.FolderFile_BlockedName, "U+202E")], window.Files.Select(file => file.Detail));

        window.SelectedFile = window.Files[1];
        await window.OpenOnServerCommand.ExecuteAsync();
        Assert.Equal([(FolderPlace.Server, Hidden)], opened);
    }

    [Fact]
    public async Task Download_ShowsThemAsBlocked_AndCopiesTheRest()
    {
        _fx.OnServer("nová.jpg", "nová");
        var vm = await StartAsync();

        await vm.DownloadCommand.ExecuteAsync();

        var folder = Assert.Single(Assert.Single(_dialogs.DownloadWindows).Folders);
        var blocked = folder.Groups.Single(group => group.IsBlocked);
        Assert.Equal(["nastroj.exe", HiddenShown], blocked.Files.Select(file => file.RelativePath));
        Assert.Equal([TextFormat.Format(Strings.FolderFile_BlockedType, ".exe"), TextFormat.Format(Strings.FolderFile_BlockedName, "U+202E")], blocked.Files.Select(file => file.Reason));
        Assert.Equal((1, 2), (folder.SelectedCount, folder.BlockedCount));
        Assert.True(File.Exists(_fx.PcFile("nová.jpg")));
        Assert.False(File.Exists(_fx.PcFile("nastroj.exe")));

        // The preparation has warned about them; the download itself does not repeat it file by file.
        Assert.Equal([Line("nastroj.exe", HiddenShown)], Problems(vm));
        Assert.Contains(vm.LogEntries, entry => entry.Level == LogLevel.Success && entry.Message == TextFormat.Format(Strings.Log_DownloadDone, new OperationSummary { Done = 1 }.Text));
    }

    [Fact]
    public async Task Upload_DoesNotOpenOnlyBecauseOfThem()
    {
        _fx.OnPc(Hidden, "jiný obsah");
        _fx.OnPc("spustit.cmd", "text");
        var vm = await StartAsync();

        await vm.UploadCommand.ExecuteAsync();
        Assert.Empty(_dialogs.UploadWindows);
        Assert.Equal([Strings.Main_NothingToUpload], _dialogs.Infos);

        _fx.OnPc("nová.jpg", "nová");
        await vm.UploadCommand.ExecuteAsync();

        var blocked = Assert.Single(Assert.Single(_dialogs.UploadWindows).Folders).LaterGroups.Single(group => group.IsBlocked);
        Assert.Equal(["spustit.cmd", HiddenShown], blocked.Files.Select(file => file.RelativePath));
        Assert.Equal([_fx.ServerFile("spustit.cmd"), _fx.ServerFile(HiddenShown)], blocked.Files.Select(file => file.ToolTip));
        Assert.True(File.Exists(_fx.ServerFile("nová.jpg")));
        Assert.False(File.Exists(_fx.ServerFile("spustit.cmd")));
        Assert.Equal("text", File.ReadAllText(_fx.ServerFile(Hidden)));
    }
}
