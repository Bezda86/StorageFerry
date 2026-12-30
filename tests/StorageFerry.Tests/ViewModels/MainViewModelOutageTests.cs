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
/// The server stops answering while the content of a managed folder is compared, before the window of the download opens
/// (docs/rozbor_m5.md, 14, question 11): what the main window says. Data only in a temporary folder (CLAUDE.md, rule 8).
/// </summary>
public sealed class MainViewModelOutageTests : IDisposable
{
    private readonly FolderFixture _fx = new();
    private readonly FakeDialogs _dialogs = new();
    private MainViewModel? _vm;

    public void Dispose()
    {
        _vm?.Dispose();
        _fx.Dispose();
    }

    [Fact]
    public async Task ServerGoneDuringThePreparation_IsInTheLogOnce_AndTheFolderCannotBeChosen()
    {
        _fx.NotCompared(10);
        using var connection = new LostConnection(_fx.Ws.Server, Outage.NetworkError);
        var content = new ComparedContent(connection, _fx.ServerFolder, loseAfter: 3);
        var store = new AppDataStore(_fx.Ws.AppData);
        store.SaveSettings(_fx.Settings);
        _vm = new MainViewModel(new AppVersion("0.4.2", "1a2b3c4"), AppLanguage.English, store, new AppLog(null), _dialogs, new FakeShell(), new ImmediateDispatcher(), new FakeDriveLookup(), _fx.OperationService(content, connection));
        await _vm.InitializeAsync();
        _dialogs.OnChooseDownload = _ => false;

        await _vm.DownloadCommand.ExecuteAsync();

        var folder = Assert.Single(Assert.Single(_dialogs.DownloadWindows).Folders);
        Assert.Equal((true, TextFormat.Format(Strings.Check_ServerUnavailable, 5)), (folder.IsBlocked, folder.Reason));
        var problems = _vm.LogEntries.Where(entry => entry.Level is LogLevel.Warning or LogLevel.Error).Select(entry => entry.Message);
        Assert.Equal([TextFormat.Format(Strings.Log_ServerUnavailable, ReachabilityCache.RootOf(_fx.ServerFolder), 5)], problems);
        Assert.Equal(4, content.Read);
    }
}
