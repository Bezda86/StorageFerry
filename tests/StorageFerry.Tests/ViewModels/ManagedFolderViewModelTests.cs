// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// The row of a managed folder in the main window and the window Folder files (docs/rozbor_m3b.md, 5.2 and 5.3): the
/// badge, the numbers without zeros, the tooltip, the filter and order of the files, opening a folder with the file
/// selected and the commands of the main window. Data only in a temporary folder.
/// </summary>
public sealed class ManagedFolderViewModelTests : IDisposable
{
    private readonly FolderFixture _fx = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeShell _shell = new();
    private readonly List<MainViewModel> _created = [];

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        _fx.Dispose();
    }

    /// <summary>A1 unchanged, A2 changed on the server, B2 new on the PC.</summary>
    private void CreateFiles()
    {
        _fx.Synced("Román A1.jpg", "A1");
        _fx.Synced("Román A2.jpg", "A2");
        _fx.OnServer("Román A2.jpg", "A2 v2 ze serveru", FolderFixture.Earlier.AddHours(1));
        _fx.OnPc("Román B2.jpg", "B2");
    }

    private ManagedFolderRowViewModel Row(bool onNas = false) => new(_fx.Group, _fx.Folder, _fx.Settings.EffectiveFolderNames, onNas);

    private static string Numbers(params string[] parts) => string.Join(" · ", parts);

    // ---------- Row in the main window ----------

    [Fact]
    public async Task Row_AfterCheckServer_ShowsTheSummaryAndTheNumbersWithoutZeros()
    {
        CreateFiles();
        var row = Row();
        Assert.Equal(Strings.Status_NotChecked, row.StatusText);
        Assert.True(row.IsFolder);

        var result = await _fx.CheckAsync();
        row.Apply(result, null);

        Assert.Equal(Strings.FolderStatus_DownloadAndUpload, row.StatusText);
        Assert.Equal(FileStatusKind.Warning, row.Kind);
        var numbers = Numbers(
            TextFormat.Format(Strings.FolderDetails_Files, 3),
            TextFormat.Format(Strings.FolderDetails_FromServer, 1),
            TextFormat.Format(Strings.FolderDetails_FromPc, 1));
        Assert.Equal(numbers, row.Detail);
        Assert.Equal(
            string.Join(Environment.NewLine,
                numbers,
                TextFormat.Format(Strings.Log_CheckSummaryItem, Strings.Status_ChangedOnServer, 1),
                TextFormat.Format(Strings.Log_CheckSummaryItem, Strings.FolderFileStatus_NewOnPc, 1),
                TextFormat.Format(Strings.Log_CheckSummaryItem, Strings.Status_Ok, 1)),
            row.DetailToolTip);
        Assert.Same(result, row.Result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Row_AfterTheStart_CountsTheChangesOnThePc(bool onNas)
    {
        CreateFiles();
        var row = Row(onNas);

        row.Apply(await _fx.CheckLocalAsync(), null);

        Assert.Equal(onNas ? Strings.Status_ModifiedNotChecked_OnNas : Strings.Status_ModifiedNotChecked, row.StatusText);
        Assert.Equal(TextFormat.Format(onNas ? Strings.FolderDetails_PcOnly_OnNas : Strings.FolderDetails_PcOnly, 1, 0, 0), row.Detail);
        Assert.Equal(row.Detail, row.DetailToolTip);
    }

    /// <summary>The status and the numbers stay by the comparison; the sentence about the link comes after them (docs/rozbor_m4b.md, 3.1).</summary>
    [Fact]
    public async Task Row_OfAFolderThatIsALink_NamesItInTheDetails()
    {
        _fx.Synced("Román A1.jpg", "A1");
        _fx.Ws.MoveElsewhereAndLink(_fx.PcFolder);
        var row = Row();
        var link = TextFormat.Format(Strings.Check_FolderIsLink, _fx.PcFolder);

        row.Apply(await _fx.CheckLocalAsync(), null);
        Assert.Equal((Strings.Status_NotChecked, Strings.FolderWindow_NotChecked + " " + link), (row.StatusText, row.Detail));

        row.Apply(await _fx.CheckAsync(), null);
        var numbers = TextFormat.Format(Strings.FolderDetails_Files, 1);
        Assert.Equal((Strings.Status_Ok, Numbers(numbers, link)), (row.StatusText, row.Detail));
        Assert.Equal(string.Join(Environment.NewLine, numbers, link, TextFormat.Format(Strings.Log_CheckSummaryItem, Strings.Status_Ok, 1)), row.DetailToolTip);
        using var window = new ManagedFolderViewModel(row);
        Assert.Equal(row.Detail, window.Detail);

        Directory.Delete(_fx.PcFolder);
        _fx.Ws.LinkToNowhere(_fx.PcFolder);
        row.Apply(await _fx.CheckAsync(), null);
        Assert.Equal((Strings.Status_Error, link, link), (row.StatusText, row.Detail, row.DetailToolTip));
    }

    // ---------- Window Folder files ----------

    [Fact]
    public async Task Window_ShowsOnlyChangesFirstThenAllFilesByStatus()
    {
        CreateFiles();
        var row = Row();
        row.Apply(await _fx.CheckAsync(), null);

        using var window = new ManagedFolderViewModel(row);

        Assert.Equal(TextFormat.Format(Strings.FolderWindow_Title, "Originals"), window.Title);
        Assert.Equal(3, window.AllFilesCount);
        Assert.True(window.OnlyChanges);
        Assert.Equal(["Román A2.jpg", "Román B2.jpg"], window.Files.Select(file => file.RelativePath));
        window.OnlyChanges = false;
        Assert.Equal(["Román A2.jpg", "Román B2.jpg", "Román A1.jpg"], window.Files.Select(file => file.RelativePath));
        Assert.Equal("–", window.Files[1].ServerText);
    }

    [Fact]
    public async Task Window_BeforeTheCheck_SaysSoAndShowsTheNewResultAfterIt()
    {
        CreateFiles();
        var row = Row();
        using var window = new ManagedFolderViewModel(row);
        Assert.Empty(window.Files);
        Assert.Equal(Strings.FolderWindow_NotChecked, window.Detail);

        row.Apply(await _fx.CheckAsync(), null);

        Assert.Equal(2, window.Files.Count);
        Assert.Equal(row.Detail, window.Detail);
        Assert.Equal(Strings.FolderStatus_DownloadAndUpload, window.StatusText);
    }

    /// <summary>Whether a file lies behind a link nobody knows, so its side shows "?" and not "–" (docs/rozbor_m4b.md, 3.1).</summary>
    [Fact]
    public async Task Window_OfAFileWithALinkInItsWay_ShowsThatTheSideIsNotKnown()
    {
        _fx.OnPc(@"Sklep\Román.jpg", "román");
        _fx.OnServer(@"Stavba\Hala.jpg", "hala");
        TempWorkspace.CreateJunction(_fx.ServerFile("Sklep"), Path.Combine(_fx.Ws.Elsewhere, "Sklep"));
        TempWorkspace.CreateJunction(_fx.PcFile("Stavba"), Path.Combine(_fx.Ws.Elsewhere, "Stavba"));
        var row = Row();
        row.Apply(await _fx.CheckAsync(), null);

        using var window = new ManagedFolderViewModel(row);

        Assert.Equal([@"Sklep\Román.jpg", @"Stavba\Hala.jpg"], window.Files.Select(file => file.RelativePath));
        Assert.All(window.Files, file => Assert.Equal(Strings.Status_Error, file.StatusText));
        Assert.Equal(("?", FolderFileRowViewModel.FactsText(window.Files[0].Result.Pc)), (window.Files[0].ServerText, window.Files[0].PcText));
        Assert.Equal((FolderFileRowViewModel.FactsText(window.Files[1].Result.Server), "?"), (window.Files[1].ServerText, window.Files[1].PcText));
    }

    [Fact]
    public async Task Window_OpensTheFileOnlyOnTheSideWhereItIs()
    {
        CreateFiles();
        var row = Row();
        row.Apply(await _fx.CheckAsync(), null);
        var opened = new List<(FolderPlace, string?)>();
        using var window = new ManagedFolderViewModel(row, (place, path) =>
        {
            opened.Add((place, path));
            return Task.CompletedTask;
        });

        window.SelectedFile = window.Files.Single(file => file.RelativePath == "Román B2.jpg");
        await window.OpenOnServerCommand.ExecuteAsync();
        await window.OpenOnPcCommand.ExecuteAsync();

        Assert.Equal(new (FolderPlace, string?)[] { (FolderPlace.Server, null), (FolderPlace.Pc, "Román B2.jpg") }, opened);
    }

    [Fact]
    public void SizeText_KilobytesRoundedUpUnderOneMegabyte()
    {
        Assert.Equal(TextFormat.Format(Strings.Size_Kilobytes, 1), FolderFileRowViewModel.SizeText(1));
        Assert.Equal(TextFormat.Format(Strings.Size_Kilobytes, 51), FolderFileRowViewModel.SizeText(52_000));
        Assert.Equal(TextFormat.Format(Strings.Size_Megabytes, 1.5.ToString("0.0", CultureInfo.CurrentCulture)), FolderFileRowViewModel.SizeText(1_572_864));
    }

    // ---------- Main window ----------

    private async Task<MainViewModel> MainAsync(ServerSyncService? service = null)
    {
        var store = new AppDataStore(_fx.Ws.AppData);
        store.SaveSettings(_fx.Settings);
        store.SaveState(_fx.State);
        var vm = new MainViewModel(new AppVersion("0.3.0", "1a2b3c4"), AppLanguage.English, store, new AppLog(null), _dialogs, _shell, new ImmediateDispatcher(), new FakeDriveLookup(), service ?? _fx.Service());
        _created.Add(vm);
        await vm.InitializeAsync();
        return vm;
    }

    [Fact]
    public async Task Main_RowsOfEachGroup_AndFolderFilesOnlyForAFolder()
    {
        _fx.Settings.Groups.Add(_fx.Ws.CreateGroup("Kancelář", false, "Nabídky.ods"));
        var vm = await MainAsync();

        Assert.Equal("Originals", Assert.IsType<ManagedFolderRowViewModel>(vm.Rows[0]).Name);
        Assert.IsType<FileRowViewModel>(vm.Rows[1]);
        Assert.Contains(vm.LogEntries, entry => entry.Message == TextFormat.Format(Strings.Log_FilesAndFoldersLoaded, 1, 1));
        Assert.False(vm.FolderFilesCommand.CanExecute(null));
        vm.SelectedRow = vm.Rows[1];
        Assert.False(vm.FolderFilesCommand.CanExecute(null));
        vm.SelectedRow = vm.Rows[0];
        Assert.True(vm.FolderFilesCommand.CanExecute(null));
        Assert.Null(vm.SelectedFile);

        vm.FolderFilesCommand.Execute(null);

        Assert.Equal(TextFormat.Format(Strings.FolderWindow_Title, "Originals"), Assert.Single(_dialogs.FolderWindows).Title);
    }

    [Fact]
    public async Task Main_OpenFolders_OpensTheFolderOnTheServerAndCreatesNothingOnThePc()
    {
        var vm = await MainAsync();

        await vm.OpenFoldersCommand.ExecuteAsync();

        Assert.Equal(new[] { _fx.ServerFolder }, _shell.Opened);
        Assert.Contains(vm.LogEntries, entry => entry.Level == LogLevel.Info && entry.Message == TextFormat.Format(Strings.Check_FolderNotCreatedYet, _fx.PcFolder));
        Assert.False(Directory.Exists(_fx.PcFolder));
    }

    // ---------- Download from company (docs/rozbor_m3b.md, 6) ----------

    [Fact]
    public async Task Main_Download_CopiesTheCheckedFilesOfTheFolder_LogsIt_AndChecksAgain()
    {
        CreateFiles();
        _fx.OnServer(@"Sklep 2027\Román C1.jpg", "C1");
        var vm = await MainAsync(_fx.OperationService());

        await vm.DownloadCommand.ExecuteAsync();

        var folder = Assert.Single(Assert.Single(_dialogs.DownloadWindows).Folders);
        Assert.Equal(2, folder.SelectedCount);
        Assert.Equal("A2 v2 ze serveru", File.ReadAllText(_fx.PcFile("Román A2.jpg")));
        Assert.Equal("C1", File.ReadAllText(_fx.PcFile(@"Sklep 2027\Román C1.jpg")));
        Assert.Equal("B2", File.ReadAllText(_fx.PcFile("Román B2.jpg")));
        var parts = TextFormat.Format(Strings.Log_Part_New, 1) + ", " + TextFormat.Format(Strings.Log_Part_Changed, 1);
        Assert.Contains(vm.LogEntries, entry => entry.Level == LogLevel.Success && entry.Message == TextFormat.Format(Strings.Log_FolderDownloaded, "Originals", parts, _fx.PcFolder));
        Assert.Contains(vm.LogEntries, entry => entry.Message == TextFormat.Format(Strings.Log_FolderCreatedOnPc, "Originals", "Sklep 2027"));
        Assert.Equal(Strings.FolderStatus_ToUpload, Assert.IsType<ManagedFolderRowViewModel>(vm.Rows[0]).StatusText);
        var saved = new AppDataStore(_fx.Ws.AppData).LoadState(out _).FindFolder(_fx.Folder.Id)!;
        Assert.NotNull(saved.Find(@"Sklep 2027\Román C1.jpg"));
        Assert.NotNull(saved.LastDownloadUtc);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Main_Download_FolderUnchecked_WritesNothing()
    {
        CreateFiles();
        var vm = await MainAsync(_fx.OperationService());
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc);
        _dialogs.OnChooseDownload = window =>
        {
            window.Folders[0].IsSelected = false;
            return window.ConfirmCommand.CanExecute(null);
        };

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc));
        Assert.Contains(vm.LogEntries, entry => entry.Message == Strings.Log_Download_Cancelled);
    }

    // ---------- Upload to company (docs/rozbor_m3b.md, 7) ----------

    [Fact]
    public async Task Main_Upload_WritesTheCheckedFilesOfTheFolder_LogsIt_AndChecksAgain()
    {
        CreateFiles();
        _fx.OnPc(@"Sklep 2027\Román C1.jpg", "C1");
        var vm = await MainAsync(_fx.OperationService());
        Assert.Empty(vm.Files);
        Assert.True(vm.UploadCommand.CanExecute(null));

        await vm.UploadCommand.ExecuteAsync();

        var window = Assert.Single(_dialogs.UploadWindows);
        var folder = Assert.Single(window.Folders);
        Assert.Equal(2, folder.SelectedCount);
        Assert.Equal(new[] { Path.Combine(_fx.ServerFolder, "Sklep 2027") }, folder.NewSubfolders);
        Assert.Equal("B2", File.ReadAllText(_fx.ServerFile("Román B2.jpg")));
        Assert.Equal("C1", File.ReadAllText(_fx.ServerFile(@"Sklep 2027\Román C1.jpg")));
        Assert.Equal("A2", File.ReadAllText(_fx.PcFile("Román A2.jpg")));
        Assert.Contains(vm.LogEntries, entry => entry.Message == TextFormat.Format(Strings.Log_FolderCreated, _fx.ServerFile("Sklep 2027")));
        Assert.Contains(vm.LogEntries, entry => entry.Level == LogLevel.Success
            && entry.Message == TextFormat.Format(Strings.Log_FolderUploaded, "Originals", TextFormat.Format(Strings.Log_Part_New, 2), _fx.ServerFolder));
        Assert.Equal(Strings.FolderStatus_ToDownload, Assert.IsType<ManagedFolderRowViewModel>(vm.Rows[0]).StatusText);
        var saved = new AppDataStore(_fx.Ws.AppData).LoadState(out _).FindFolder(_fx.Folder.Id)!;
        Assert.NotNull(saved.Find(@"Sklep 2027\Román C1.jpg"));
        Assert.NotNull(saved.LastUploadUtc);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Main_Upload_WithoutChanges_OnlySaysSo()
    {
        _fx.Synced("Román A1.jpg", "A1");
        _fx.OnServer("Román Z9.jpg", "jen na serveru");
        var vm = await MainAsync(_fx.OperationService());
        var server = _fx.Ws.DetailedSnapshot(_fx.Ws.Server);

        await vm.UploadCommand.ExecuteAsync();

        Assert.Empty(_dialogs.UploadWindows);
        Assert.Equal(new[] { Strings.Main_NothingToUpload }, _dialogs.Infos);
        Assert.Equal(server, _fx.Ws.DetailedSnapshot(_fx.Ws.Server));
    }

    [Fact]
    public async Task Main_Upload_FolderUnchecked_WritesNothing()
    {
        CreateFiles();
        var vm = await MainAsync(_fx.OperationService());
        var server = _fx.Ws.DetailedSnapshot(_fx.Ws.Server);
        _dialogs.OnConfirmUpload = window =>
        {
            window.Folders[0].IsSelected = false;
            return window.ConfirmCommand.CanExecute(null);
        };

        await vm.UploadCommand.ExecuteAsync();

        Assert.Equal(server, _fx.Ws.DetailedSnapshot(_fx.Ws.Server));
        Assert.Contains(vm.LogEntries, entry => entry.Message == Strings.Log_Upload_Cancelled);
    }
}
