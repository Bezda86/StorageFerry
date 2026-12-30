// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Links in the managed folders in the check and in the windows (docs/rozbor_m4b.md, 3.1 and 3.2): in place of the managed
/// folder and of a subfolder, on the server and on the PC. A file with a link, a hidden or a system item in its way on the
/// other side has the status Error, and only the window that would write there shows it, without a checkbox. The links are
/// there before the check; they are real junctions, in the workspace only (CLAUDE.md, rule 8).
/// </summary>
public sealed class FolderLinkWindowTests : IDisposable
{
    private readonly FolderFixture _fx = new("Výkresy");

    public void Dispose() => _fx.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DateTime Recently => DateTime.UtcNow.AddMinutes(-5);

    private static string IsLink(string folder) => TextFormat.Format(Strings.Check_FolderIsLink, folder);

    private static FolderFileResult FileOf(FolderCheckResult result, string relativePath) => result.Files.Single(file => file.RelativePath == relativePath);

    private static IEnumerable<string> PathsOf(FolderCheckResult result) => result.Files.Select(file => file.RelativePath);

    private void UseMode(bool temporaryMode)
    {
        if (temporaryMode)
            _fx.UseTemporaryMode();
    }

    /// <summary>The subfolder Sklep is a link on one side; on the other one it has a file with a baseline and a new one. Hala.pdf is new there too.</summary>
    private string SubfolderIsALink(FolderPlace place)
    {
        _fx.Synced(@"Sklep\Poezie.pdf", "poezie");
        var folder = place == FolderPlace.Server ? _fx.ServerFile("Sklep") : _fx.PcFile("Sklep");
        Directory.Delete(folder, recursive: true);
        TempWorkspace.CreateJunction(folder, Path.Combine(_fx.Ws.Elsewhere, "Sklep"));
        if (place == FolderPlace.Server)
        {
            _fx.OnPc(@"Sklep\Román.pdf", "román");
            _fx.OnPc("Hala.pdf", "hala");
        }
        else
        {
            _fx.OnServer(@"Sklep\Román.pdf", "román");
            _fx.OnServer("Hala.pdf", "hala");
        }
        return folder;
    }

    private static string Skipped(FolderPlace place, bool temporaryMode, string path) => TextFormat.Format(
        place == FolderPlace.Server ? Strings.FolderFile_SkippedOnServer : temporaryMode ? Strings.FolderFile_SkippedOnPc_OnNas : Strings.FolderFile_SkippedOnPc,
        path);

    // ------------------------------------------------------------------ The managed folder is a link

    [Theory]
    [InlineData(FolderPlace.Server, false)]
    [InlineData(FolderPlace.Pc, false)]
    [InlineData(FolderPlace.Server, true)]
    [InlineData(FolderPlace.Pc, true)]
    public async Task CheckServer_ComparesAFolderBehindALinkAndNamesIt(FolderPlace place, bool temporaryMode)
    {
        UseMode(temporaryMode);
        _fx.Synced("Hala.pdf", "hala");
        _fx.OnServer("Dvůr.pdf", "dvůr");
        var folder = place == FolderPlace.Server ? _fx.ServerFolder : _fx.PcFolder;
        _fx.Ws.MoveElsewhereAndLink(folder);

        var round = await _fx.Service().CheckAsync([], _fx.Folders, _fx.State, cancellationToken: Token);

        var result = round.Folders[0];
        Assert.Equal(ManagedFolderState.ToDownload, result.State);
        Assert.Equal([FolderFileState.NewOnServer, FolderFileState.Unchanged], result.Files.Select(file => file.State));
        Assert.Equal((place == FolderPlace.Server ? folder : null, place == FolderPlace.Pc ? folder : null), (result.ServerLink, result.PcLink));
        Assert.Equal(IsLink(folder), result.LinkDetail);
        Assert.Equal([new FolderLink("Výkresy", folder)], round.FolderLinks);
        Assert.Empty(result.Links);
    }

    [Fact]
    public async Task CheckAfterTheStart_KnowsOnlyTheLinkOnThePc()
    {
        _fx.Synced("Hala.pdf", "hala");
        _fx.Ws.MoveElsewhereAndLink(_fx.ServerFolder);
        _fx.Ws.MoveElsewhereAndLink(_fx.PcFolder);

        var result = await _fx.CheckLocalAsync();

        Assert.Equal(ManagedFolderState.NotChecked, result.State);
        Assert.Equal((null, _fx.PcFolder), (result.ServerLink, result.PcLink));
    }

    /// <summary>The link on the PC is known also when there is nothing to compare it with.</summary>
    [Fact]
    public async Task WithoutTheFolderOnTheServer_TheLinkOnThePcIsKnown()
    {
        _fx.Synced("Hala.pdf", "hala");
        Directory.Delete(_fx.ServerFolder, recursive: true);
        _fx.Ws.MoveElsewhereAndLink(_fx.PcFolder);

        var result = await _fx.CheckAsync();

        Assert.Equal(ManagedFolderState.ServerFolderMissing, result.State);
        Assert.Equal(_fx.PcFolder, result.PcLink);
    }

    /// <summary>The server without its answer, at the probe or later at a listing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutTheServer_TheLinkOnThePcIsKnown(bool atOnce)
    {
        _fx.Synced("Hala.pdf", "hala");
        _fx.Ws.MoveElsewhereAndLink(_fx.PcFolder);
        using var paths = new HangingPaths();
        using var reader = new HangingCheckReader();
        if (!atOnce)
            reader.HangUnder(_fx.Ws.Server);

        var result = await _fx.CheckAsync(_fx.Service(reader, atOnce ? paths.Under(_fx.Ws.Server) : null, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300)));

        Assert.Equal((ManagedFolderState.ServerUnavailable, _fx.PcFolder), (result.State, result.PcLink));
    }

    [Theory]
    [InlineData(FolderPlace.Server)]
    [InlineData(FolderPlace.Pc)]
    public async Task ALinkThatLeadsNowhere_IsTheReasonAndNotAMessageOfWindows(FolderPlace place)
    {
        _fx.Synced("Hala.pdf", "hala");
        var folder = place == FolderPlace.Server ? _fx.ServerFolder : _fx.PcFolder;
        _fx.Ws.LinkToNowhere(folder);

        var result = await _fx.CheckAsync();

        Assert.Equal((ManagedFolderState.Error, string.Empty, null), (result.State, result.Detail, result.ErrorMessage));
        Assert.Equal(IsLink(folder), result.LinkDetail);
        Assert.Equal(IsLink(folder), (await _fx.PlanDownloadAsync()).Blocked);
        Assert.Equal(IsLink(folder), (await _fx.PlanUploadAsync())!.Blocked);
    }

    /// <summary>Another error behind the link keeps its message.</summary>
    [Fact]
    public async Task ALinkedFolderThatCannotBeRead_KeepsTheMessage()
    {
        _fx.Synced(@"Sklep\Hala.pdf", "hala");
        _fx.Ws.MoveElsewhereAndLink(_fx.PcFolder);
        using var reader = new HangingCheckReader();
        reader.Fail(_fx.PcFile("Sklep"), new UnauthorizedAccessException("Přístup odepřen."));

        var result = await _fx.CheckAsync(_fx.Service(reader));

        Assert.Equal((ManagedFolderState.Error, "Přístup odepřen.", _fx.PcFolder), (result.State, result.ErrorMessage, result.PcLink));
        Assert.Equal(TextFormat.Format(Strings.Check_Error, "Přístup odepřen."), result.Detail);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALinkOnThePc_StopsTheDownloadOfTheWholeFolder(bool temporaryMode)
    {
        UseMode(temporaryMode);
        _fx.Synced("Hala.pdf", "hala");
        _fx.OnPc("Hala.pdf", "moje úprava", Recently);
        _fx.OnServer("Dvůr.pdf", "dvůr");
        _fx.Ws.MoveElsewhereAndLink(_fx.PcFolder);

        var download = await _fx.PlanDownloadAsync();
        var upload = await _fx.PlanUploadAsync();

        Assert.Equal((false, IsLink(_fx.PcFolder)), (download.CanDownload, download.Blocked));
        Assert.Empty(download.Files);
        Assert.NotNull(upload);
        Assert.True(upload.CanUpload);
        Assert.Equal([("Hala.pdf", FolderUploadAction.Changed)], upload.Files.Select(file => (file.RelativePath, file.Action)));
    }

    [Fact]
    public async Task ALinkOnTheServer_StopsTheUploadOfTheWholeFolder()
    {
        _fx.Synced("Hala.pdf", "hala");
        _fx.OnPc(@"Nové\Schéma.pdf", "schéma");
        _fx.OnServer("Dvůr.pdf", "dvůr");
        _fx.Ws.MoveElsewhereAndLink(_fx.ServerFolder);

        var download = await _fx.PlanDownloadAsync();
        var upload = await _fx.PlanUploadAsync();

        Assert.True(download.CanDownload);
        Assert.Equal([("Dvůr.pdf", FolderDownloadAction.New)], download.Files.Select(file => (file.RelativePath, file.Action)));
        Assert.NotNull(upload);
        Assert.Equal((false, IsLink(_fx.ServerFolder)), (upload.CanUpload, upload.Blocked));
        Assert.Empty(upload.Files);
    }

    /// <summary>A link alone does not open the window of the upload.</summary>
    [Fact]
    public async Task ALinkOnTheServer_WithNothingToUpload_IsNotShown()
    {
        _fx.Synced("Hala.pdf", "hala");
        _fx.OnServer("Dvůr.pdf", "dvůr");
        _fx.Ws.MoveElsewhereAndLink(_fx.ServerFolder);

        Assert.True((await _fx.PrepareUploadAsync()).IsEmpty);
    }

    // ------------------------------------------------------------------ A subfolder is a link

    [Theory]
    [InlineData(FolderPlace.Server, false)]
    [InlineData(FolderPlace.Pc, false)]
    [InlineData(FolderPlace.Server, true)]
    [InlineData(FolderPlace.Pc, true)]
    public async Task FilesWithALinkInTheirWay_AreErrorsAndNotNewOrDeleted(FolderPlace place, bool temporaryMode)
    {
        UseMode(temporaryMode);
        var link = SubfolderIsALink(place);

        var result = await _fx.CheckAsync();

        Assert.Equal(place == FolderPlace.Server ? ManagedFolderState.ToUpload : ManagedFolderState.ToDownload, result.State);
        Assert.Equal(["Hala.pdf", @"Sklep\Poezie.pdf", @"Sklep\Román.pdf"], PathsOf(result).Order(StringComparer.Ordinal));
        foreach (var path in new[] { @"Sklep\Poezie.pdf", @"Sklep\Román.pdf" })
        {
            var file = FileOf(result, path);
            Assert.Equal((FolderFileState.Error, FolderFileState.Error), (file.State, file.Comparison));
            Assert.Equal(new SkippedItem(place, link), file.InTheWay);
            Assert.Equal(Skipped(place, temporaryMode, link), file.Detail);
            Assert.Null(file.ErrorMessage);
            Assert.Equal(place == FolderPlace.Server, file.Server is null);
            Assert.Equal(place == FolderPlace.Pc, file.Pc is null);
        }
        Assert.True(FileOf(result, @"Sklep\Poezie.pdf").HasBaseline);
        Assert.False(FileOf(result, @"Sklep\Román.pdf").HasBaseline);
        Assert.Equal([link], result.Links);
        Assert.Equal(1, result.Skipped);
    }

    /// <summary>A file behind a link on the server: only the upload would write there. Its subfolder is not among the new ones.</summary>
    [Fact]
    public async Task ALinkInASubfolderOnTheServer_IsShownOnlyInTheUpload()
    {
        var link = SubfolderIsALink(FolderPlace.Server);

        var upload = await _fx.PlanUploadAsync();
        var download = await _fx.PlanDownloadAsync();

        Assert.NotNull(upload);
        Assert.Equal(
            [("Hala.pdf", FolderUploadAction.New, null), (@"Sklep\Poezie.pdf", FolderUploadAction.Blocked, Skipped(FolderPlace.Server, false, link)), (@"Sklep\Román.pdf", FolderUploadAction.Blocked, Skipped(FolderPlace.Server, false, link))],
            upload.Files.Select(file => (file.RelativePath, file.Action, file.Blocked)));
        Assert.All(upload.Files, file => Assert.Empty(file.NewFolders));
        Assert.True(download.CanDownload);
        Assert.Empty(download.Files);
    }

    [Fact]
    public async Task ALinkInASubfolderOnThePc_IsShownOnlyInTheDownload()
    {
        var link = SubfolderIsALink(FolderPlace.Pc);

        var upload = await _fx.PlanUploadAsync();
        var download = await _fx.PlanDownloadAsync();

        Assert.Equal(
            [("Hala.pdf", FolderDownloadAction.New, null), (@"Sklep\Poezie.pdf", FolderDownloadAction.Blocked, Skipped(FolderPlace.Pc, false, link)), (@"Sklep\Román.pdf", FolderDownloadAction.Blocked, Skipped(FolderPlace.Pc, false, link))],
            download.Files.Select(file => (file.RelativePath, file.Action, file.Blocked)));
        Assert.All(download.Files, file => Assert.Empty(file.NewFolders));
        Assert.Null(upload);
    }

    /// <summary>After the start the files are compared with their baselines only: a file behind the link is not deleted.</summary>
    [Fact]
    public async Task CheckAfterTheStart_DoesNotTakeAFileBehindALinkForDeleted()
    {
        var link = SubfolderIsALink(FolderPlace.Pc);

        var result = await _fx.CheckLocalAsync();

        Assert.Equal(ManagedFolderState.NotChecked, result.State);
        var file = Assert.Single(result.Files);
        Assert.Equal((@"Sklep\Poezie.pdf", FolderFileState.Error, new SkippedItem(FolderPlace.Pc, link)), (file.RelativePath, file.State, file.InTheWay));
    }

    /// <summary>A hidden subfolder or file is there although the check does not list it (question 4 of the analysis).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHiddenItem_IsInTheWayToo(bool folder)
    {
        _fx.OnServer(@"Sklep\Hala.pdf", "hala na serveru");
        var hidden = folder ? _fx.ServerFile("Sklep") : _fx.ServerFile(@"Sklep\Hala.pdf");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        _fx.OnPc(@"Sklep\Hala.pdf", "hala na PC");

        var result = await _fx.CheckAsync();
        var upload = await _fx.PlanUploadAsync();

        Assert.Equal(new SkippedItem(FolderPlace.Server, hidden), Assert.Single(result.Files).InTheWay);
        Assert.Empty(result.Links);
        Assert.Equal(Skipped(FolderPlace.Server, false, hidden), Assert.Single(upload!.Files).Blocked);
    }

    // ------------------------------------------------------------------ The baselines

    /// <summary>
    /// Deleted on the PC, the subfolder on the server is a link for a while: nobody knows whether the file is gone, so after
    /// a download it is still deleted on the PC and comes back only when the user asks for it (CLAUDE.md, rule 3).
    /// </summary>
    [Fact]
    public async Task AFileBehindALink_KeepsItsBaseline()
    {
        _fx.Synced(@"Sklep\Poezie.pdf", "poezie");
        _fx.Synced("Hala.pdf", "hala");
        File.Delete(_fx.PcFile(@"Sklep\Poezie.pdf"));
        File.Delete(_fx.PcFile("Hala.pdf"));
        File.Delete(_fx.ServerFile("Hala.pdf"));
        _fx.OnServer("Dvůr.pdf", "dvůr");
        var target = _fx.Ws.MoveElsewhereAndLink(_fx.ServerFile("Sklep"));

        Assert.Equal(1, (await _fx.DownloadAsync()).Done);

        Assert.Equal(["Dvůr.pdf", @"Sklep\Poezie.pdf"], _fx.State.FindFolder(_fx.Folder.Id)!.Files.Keys.Order(StringComparer.Ordinal));
        Directory.Delete(_fx.ServerFile("Sklep"));
        Directory.Move(target, _fx.ServerFile("Sklep"));
        Assert.Equal(FolderFileState.DeletedOnPc, FileOf(await _fx.CheckAsync(), @"Sklep\Poezie.pdf").State);
    }

    [Fact]
    public async Task AfterAnUpload_AFileBehindALinkKeepsItsBaselineToo()
    {
        _fx.Synced(@"Sklep\Poezie.pdf", "poezie");
        File.Delete(_fx.PcFile(@"Sklep\Poezie.pdf"));
        _fx.OnPc("Hala.pdf", "hala");
        _fx.Ws.MoveElsewhereAndLink(_fx.ServerFile("Sklep"));

        Assert.Equal(1, (await _fx.UploadAsync()).Done);

        Assert.Equal(["Hala.pdf", @"Sklep\Poezie.pdf"], _fx.State.FindFolder(_fx.Folder.Id)!.Files.Keys.Order(StringComparer.Ordinal));
    }

    // ------------------------------------------------------------------ Nothing is written

    [Fact]
    public async Task TheCheckAndBothPreparations_WriteNothing()
    {
        SubfolderIsALink(FolderPlace.Server);
        _fx.OnServer(@"Dvůr\Plán.pdf", "plán");
        TempWorkspace.CreateJunction(_fx.PcFile("Dvůr"), Path.Combine(_fx.Ws.Elsewhere, "Dvůr"));
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Root);

        await _fx.CheckLocalAsync();
        await _fx.CheckAsync();
        await _fx.PlanDownloadAsync();
        await _fx.PlanUploadAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Root));
    }
}
