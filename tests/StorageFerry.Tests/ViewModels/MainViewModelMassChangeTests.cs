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
/// A mass change of a managed folder in the main window, in the windows of the download and the upload and in the question
/// before so many files are overwritten (CLAUDE.md, rule 12; docs/rozbor_m4c.md, 3.3). Data only in a temporary folder
/// (CLAUDE.md, rule 8).
/// </summary>
public sealed class MainViewModelMassChangeTests : IDisposable
{
    private readonly FolderFixture _fx = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly List<MainViewModel> _created = [];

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
        var vm = new MainViewModel(new AppVersion("0.4.1", "1a2b3c4"), AppLanguage.English, store, new AppLog(null), _dialogs, new FakeShell(), new ImmediateDispatcher(), new FakeDriveLookup(), _fx.OperationService());
        _created.Add(vm);
        await vm.InitializeAsync();
        return vm;
    }

    private static List<string> Warnings(MainViewModel vm) =>
        vm.LogEntries.Reverse().Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).ToList();

    private static string Warning(string place, int changed, int known) =>
        TextFormat.Format(Strings.Log_FolderMassChange, "Originals", place, changed, known);

    private static string NotConfirmed(string folder, int files) => TextFormat.Format(Strings.Log_MassChangeNotConfirmed, folder, files);

    /// <summary>The files the user checks in the windows: everything that can be checked.</summary>
    private void CheckEverything()
    {
        _dialogs.OnChooseDownload = window =>
        {
            foreach (var file in window.Folders.SelectMany(folder => folder.Groups).SelectMany(group => group.Files))
                file.IsSelected = true;
            window.ConfirmCommand.Execute(null);
            return true;
        };
        _dialogs.OnConfirmUpload = window =>
        {
            foreach (var file in window.Folders.SelectMany(folder => folder.NewGroups.Concat(folder.LaterGroups)).SelectMany(group => group.Files))
                file.IsSelected = true;
            window.ConfirmCommand.Execute(null);
            return true;
        };
    }

    // ------------------------------------------------------------------ The main window

    [Fact]
    public async Task TheCheck_WarnsOnce_AndAgainOnlyWhenMoreFilesChangeOrItHappensAnew()
    {
        var photos = _fx.SyncedPhotos(30);
        _fx.OverwrittenOnPc(photos.Take(20));
        var vm = await StartAsync();
        var row = Assert.Single(vm.ManagedFolders);

        // Right after the start only the PC is known.
        var onPc = TextFormat.Format(Strings.FolderDetails_MassChange, Strings.Folder_Place_Pc);
        Assert.Equal(TextFormat.Format(Strings.FolderDetails_PcOnly, 0, 20, 0) + " · " + onPc, row.Detail);
        Assert.Equal([Warning(Strings.Folder_Place_Pc, 20, 30)], Warnings(vm));

        _fx.OnServer("nová.jpg", "nová");
        await vm.CheckServerCommand.ExecuteAsync();
        await vm.CheckServerCommand.ExecuteAsync();
        Assert.Equal(string.Join(" · ", TextFormat.Format(Strings.FolderDetails_Files, 31), onPc, TextFormat.Format(Strings.FolderDetails_FromServer, 1), TextFormat.Format(Strings.FolderDetails_FromPc, 20)), row.Detail);
        Assert.Equal((Strings.FolderStatus_DownloadAndUpload, FileStatusKind.Warning), (row.StatusText, row.Kind));
        Assert.Single(Warnings(vm));

        // Two files are restored, then the attack goes on.
        foreach (var photo in photos.Take(2))
            _fx.OnPc(photo, photo);
        _fx.OverwrittenOnPc(photos.Skip(20).Take(4));
        await vm.CheckServerCommand.ExecuteAsync();
        Assert.Equal([Warning(Strings.Folder_Place_Pc, 20, 30), Warning(Strings.Folder_Place_Pc, 22, 30)], Warnings(vm));
        foreach (var photo in photos.Skip(2).Take(1))
            _fx.OnPc(photo, photo);
        await vm.CheckServerCommand.ExecuteAsync();
        Assert.Equal(2, Warnings(vm).Count);

        // The user restores all of them, and it happens anew with fewer files than before.
        foreach (var photo in photos)
            _fx.OnPc(photo, photo);
        await vm.CheckServerCommand.ExecuteAsync();
        Assert.DoesNotContain(onPc, row.Detail, StringComparison.Ordinal);
        _fx.OverwrittenOnPc(photos.Take(20));
        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal([Warning(Strings.Folder_Place_Pc, 20, 30), Warning(Strings.Folder_Place_Pc, 22, 30), Warning(Strings.Folder_Place_Pc, 20, 30)], Warnings(vm));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCheck_NamesBothSides(bool temporaryMode)
    {
        if (temporaryMode)
            _fx.UseTemporaryMode();
        var photos = _fx.SyncedPhotos(40);
        _fx.OverwrittenOnServer(photos.Take(20));
        _fx.OverwrittenOnPc(photos.Skip(20));
        var working = temporaryMode ? Strings.Folder_Place_Nas : Strings.Folder_Place_Pc;
        var vm = await StartAsync();

        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Contains(TextFormat.Format(Strings.FolderDetails_MassChange, Strings.Folder_Place_Server + ", " + working), vm.ManagedFolders[0].Detail, StringComparison.Ordinal);
        Assert.Contains(TextFormat.Format(Strings.FolderDetails_MassChange, Strings.Folder_Place_Server + ", " + working), vm.ManagedFolders[0].DetailToolTip, StringComparison.Ordinal);
        Assert.Equal([Warning(working, 20, 40), Warning(Strings.Folder_Place_Server, 20, 40)], Warnings(vm));
    }

    /// <summary>A server that does not answer once says nothing about the files: the same change is not reported anew.</summary>
    [Fact]
    public async Task TheCheck_ForgetsNothingWhenTheServerDoesNotAnswer()
    {
        _fx.OverwrittenOnServer(_fx.SyncedPhotos(20));
        var vm = await StartAsync();
        await vm.CheckServerCommand.ExecuteAsync();

        Directory.Move(_fx.Group.ServerRoot, _fx.Group.ServerRoot + " bez VPN");
        await vm.CheckServerCommand.ExecuteAsync();
        Directory.Move(_fx.Group.ServerRoot + " bez VPN", _fx.Group.ServerRoot);
        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Single(Warnings(vm), warning => warning == Warning(Strings.Folder_Place_Server, 20, 20));
    }

    // ------------------------------------------------------------------ Download from company

    [Fact]
    public async Task Download_TheWindowSaysWhy_AndTheNewFilesGoWithoutAQuestion()
    {
        var photos = _fx.SyncedPhotos(20);
        _fx.OverwrittenOnServer(photos);
        _fx.OnServer("nová.jpg", "nová");
        var vm = await StartAsync();

        await vm.DownloadCommand.ExecuteAsync();

        var folder = Assert.Single(Assert.Single(_dialogs.DownloadWindows).Folders);
        Assert.Equal((true, TextFormat.Format(Strings.Folder_MassChange, 20, 20)), (folder.HasMassChange, folder.MassChangeText));
        Assert.Equal([true, false], folder.Groups.Select(group => group.IsSelected));
        Assert.Empty(_dialogs.Confirmations);
        Assert.True(File.Exists(_fx.PcFile("nová.jpg")));
        Assert.All(photos, photo => Assert.Equal(photo, File.ReadAllText(_fx.PcFile(photo))));
        Assert.Equal([Warning(Strings.Folder_Place_Server, 20, 20)], Warnings(vm));
    }

    [Fact]
    public async Task Download_AFewCheckedFiles_NeedNoQuestion()
    {
        var photos = _fx.SyncedPhotos(20);
        _fx.OverwrittenOnServer(photos);
        var vm = await StartAsync();
        _dialogs.OnChooseDownload = window =>
        {
            foreach (var file in window.Folders[0].Groups[0].Files.Take(3))
                file.IsSelected = true;
            window.ConfirmCommand.Execute(null);
            return true;
        };

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Empty(_dialogs.Confirmations);
        Assert.Equal(3, photos.Count(photo => File.ReadAllText(_fx.PcFile(photo)) == "zašifrováno na serveru " + photo));
        Assert.Equal([Warning(Strings.Folder_Place_Server, 20, 20)], Warnings(vm));
    }

    /// <summary>No leaves out only the changed files of its folder; the new files there and the other folder are downloaded.</summary>
    [Fact]
    public async Task Download_AsksForEachFolder_AndNoLeavesOutOnlyItsChangedFiles()
    {
        var photos = _fx.SyncedPhotos(20);
        _fx.OverwrittenOnServer(photos);
        _fx.OnServer("nová.jpg", "nová");
        var icons = _fx.AddFolder("Labels");
        for (var number = 1; number <= 5; number++)
        {
            var path = Path.Combine(_fx.Group.ServerRoot, "Labels", $"{number}.svg");
            TempWorkspace.WriteFile(path, "ikona", FolderFixture.Earlier);
            Baselines.DownloadFolderFile(_fx.Group, icons, $"{number}.svg", _fx.State);
            TempWorkspace.WriteFile(path, "jiná ikona", FolderFixture.Earlier.AddHours(1));
        }
        var vm = await StartAsync();
        CheckEverything();
        _dialogs.OnConfirm = (title, message) =>
        {
            Assert.Equal(Strings.Download_Title, title);
            return message.Contains("Labels", StringComparison.Ordinal);
        };

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal(
            [
                TextFormat.Format(Strings.MassChange_Question, "Originals", 20, 20, _fx.PcFolder),
                TextFormat.Format(Strings.MassChange_Question, "Labels", 5, 5, Path.Combine(_fx.Group.PcRoot, "Labels")),
            ],
            _dialogs.Confirmations);
        Assert.All(photos, photo => Assert.Equal(photo, File.ReadAllText(_fx.PcFile(photo))));
        Assert.Equal("nová", File.ReadAllText(_fx.PcFile("nová.jpg")));
        Assert.All(Directory.GetFiles(Path.Combine(_fx.Group.PcRoot, "Labels")), path => Assert.Equal("jiná ikona", File.ReadAllText(path)));
        Assert.Contains(vm.LogEntries, entry => entry.Level == LogLevel.Info && entry.Message == NotConfirmed("Originals", 20));
        Assert.Contains(vm.LogEntries, entry => entry.Level == LogLevel.Success && entry.Message == TextFormat.Format(Strings.Log_DownloadDone, new OperationSummary { Done = 6 }.Text));
    }

    /// <summary>In the temporary mode the copies on the NAS are at stake, so the question names their folder there.</summary>
    [Fact]
    public async Task Download_InTheTemporaryMode_AsksAboutTheFolderOnTheNas()
    {
        _fx.UseTemporaryMode();
        var photos = _fx.SyncedPhotos(5);
        _fx.OverwrittenOnServer(photos);
        var vm = await StartAsync();
        CheckEverything();

        await vm.DownloadCommand.ExecuteAsync();

        var folder = Path.Combine(_fx.Ws.Nas, "UKÁZKA 1", "Originals");
        Assert.Equal([TextFormat.Format(Strings.MassChange_Question, "Originals", 5, 5, folder)], _dialogs.Confirmations);
        Assert.All(photos, photo => Assert.Equal("zašifrováno na serveru " + photo, File.ReadAllText(Path.Combine(folder, photo))));
    }

    // ------------------------------------------------------------------ Upload to company

    [Fact]
    public async Task Upload_WithTheAnswerNo_WritesNothingToTheServer()
    {
        var photos = _fx.SyncedPhotos(20);
        _fx.OverwrittenOnPc(photos);
        // The same on both sides without a baseline: that alone is no reason for an upload.
        _fx.OnServer("stejná.jpg", "stejná");
        _fx.OnPc("stejná.jpg", "stejná");
        var vm = await StartAsync();
        CheckEverything();
        _dialogs.OnConfirm = (_, _) => false;
        var server = _fx.Ws.DetailedSnapshot(_fx.Ws.Server);

        await vm.UploadCommand.ExecuteAsync();

        var folder = Assert.Single(Assert.Single(_dialogs.UploadWindows).Folders);
        Assert.Equal((true, TextFormat.Format(Strings.Folder_MassChange, 20, 20)), (folder.HasMassChange, folder.MassChangeText));
        Assert.Equal([TextFormat.Format(Strings.MassChange_Question, "Originals", 20, 20, _fx.ServerFolder)], _dialogs.Confirmations);
        Assert.Equal(server, _fx.Ws.DetailedSnapshot(_fx.Ws.Server));
        Assert.Contains(vm.LogEntries, entry => entry.Level == LogLevel.Info && entry.Message == NotConfirmed("Originals", 20));
        Assert.DoesNotContain(vm.LogEntries, entry => entry.Message.StartsWith(Strings.Log_UploadDone.Split('{')[0], StringComparison.Ordinal));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Upload_WithTheAnswerYes_WritesThemAll()
    {
        var photos = _fx.SyncedPhotos(20);
        _fx.OverwrittenOnPc(photos);
        var vm = await StartAsync();
        CheckEverything();
        _dialogs.OnConfirm = (title, _) => title == Strings.Upload_Title;

        await vm.UploadCommand.ExecuteAsync();

        Assert.Single(_dialogs.Confirmations);
        Assert.All(photos, photo => Assert.Equal("zašifrováno na PC " + photo, File.ReadAllText(_fx.ServerFile(photo))));
        Assert.Equal((Strings.Status_Ok, FileStatusKind.Ok), (vm.ManagedFolders[0].StatusText, vm.ManagedFolders[0].Kind));
    }

    /// <summary>By default nothing overwritten is checked, so the button of the window has nothing to upload.</summary>
    [Fact]
    public async Task Upload_ByDefaultChecksNothingOfAMassChange()
    {
        _fx.OverwrittenOnPc(_fx.SyncedPhotos(5));
        var vm = await StartAsync();

        await vm.UploadCommand.ExecuteAsync();

        var window = Assert.Single(_dialogs.UploadWindows);
        Assert.False(window.ConfirmCommand.CanExecute(null));
        Assert.Contains(vm.LogEntries, entry => entry.Message == Strings.Log_Upload_Cancelled);
    }

    // ------------------------------------------------------------------ The text in the windows

    /// <summary>Nothing of the folder can be overwritten, so there is nothing to explain: every changed copy is open on the PC.</summary>
    [Fact]
    public async Task TheWindow_SaysNothing_WhenNoChangedFileCanBeChosen()
    {
        var photos = _fx.SyncedPhotos(5);
        _fx.OverwrittenOnServer(photos);
        foreach (var photo in photos)
            TempWorkspace.CreateLibreOfficeLock(_fx.PcFile(photo), "Já", "MUJ-PC");
        var vm = await StartAsync();

        await vm.DownloadCommand.ExecuteAsync();

        var folder = Assert.Single(Assert.Single(_dialogs.DownloadWindows).Folders);
        Assert.Equal((false, string.Empty, 5), (folder.HasMassChange, folder.MassChangeText, folder.BlockedCount));
    }
}
