// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Links in the managed folders (CLAUDE.md, rule 10; docs/rozbor_m4b.md, 3 and 7): a link in place of the managed folder or
/// of a subfolder, on the server and on the PC. Nothing is written through it – no file, no subfolder – and the log says
/// why. In these tests the link appears after the window was confirmed, so only the writers stop it. The links are real
/// junctions, in the workspace only (CLAUDE.md, rule 8).
/// </summary>
public sealed class FolderLinkTests : IDisposable
{
    private const string Folder = "Originals";

    private readonly FolderFixture _fx = new(Folder);

    public void Dispose() => _fx.Dispose();

    private static DateTime Recently => DateTime.UtcNow.AddMinutes(-5);

    private static string Reason(string folder) => TextFormat.Format(Strings.Reason_FolderIsLink, folder);

    private static string NotDownloaded(string relativePath, string reason) => TextFormat.Format(Strings.Log_FolderNotDownloaded, Folder, relativePath, reason);

    private static string NotUploaded(string relativePath, string reason) => TextFormat.Format(Strings.Log_FolderNotUploaded, Folder, relativePath, reason);

    private static string FullPath(string folder, string relativePath) => relativePath.Length == 0 ? folder : Path.Combine(folder, relativePath);

    private List<string> Everything() => _fx.Ws.DetailedSnapshot(_fx.Ws.Root);

    private void UseMode(bool temporaryMode)
    {
        if (temporaryMode)
            _fx.UseTemporaryMode();
    }

    /// <summary>What somebody does when the operation comes to the point for the first time.</summary>
    private void At(OperationPoint point, Action action)
    {
        var done = false;
        _fx.OnPoint = (now, _) =>
        {
            if (done || now != point)
                return;
            done = true;
            action();
        };
    }

    // ------------------------------------------------------------------ A link after the confirmation

    /// <summary>A changed, a new and a returned file and one in a new subfolder: none of them, nor the subfolder, gets where the link leads.</summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("Sklep", false)]
    [InlineData("", true)]
    [InlineData("Sklep", true)]
    public async Task Download_WritesNothingThroughALink(string linked, bool temporaryMode)
    {
        UseMode(temporaryMode);
        _fx.Synced(@"Sklep\smazaný.jpg", "smazaný na PC");
        File.Delete(_fx.PcFile(@"Sklep\smazaný.jpg"));
        _fx.Synced(@"Sklep\změněný.jpg", "původní");
        _fx.OnServer(@"Sklep\změněný.jpg", "kolega upravil", Recently);
        _fx.OnServer(@"Sklep\nový.jpg", "nový");
        _fx.OnServer(@"Sklep\Romány\A1.jpg", "nový v nové složce");
        List<string> before = [];
        At(OperationPoint.FolderDownloadFolders, () =>
        {
            _fx.Ws.MoveElsewhereAndLink(FullPath(_fx.PcFolder, linked));
            before = Everything();
        });

        var summary = await _fx.DownloadAsync(choose: _ => true);

        Assert.Equal((0, 4, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(before, Everything());
        var reason = Reason(FullPath(_fx.PcFolder, linked));
        Assert.Equal(
            new[] { @"Sklep\nový.jpg", @"Sklep\Romány\A1.jpg", @"Sklep\smazaný.jpg", @"Sklep\změněný.jpg" }.Select(path => NotDownloaded(path, reason)).Order(StringComparer.Ordinal),
            _fx.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("Sklep", false)]
    [InlineData("", true)]
    [InlineData("Sklep", true)]
    public async Task Upload_WritesNothingThroughALink(string linked, bool temporaryMode)
    {
        UseMode(temporaryMode);
        _fx.Synced(@"Sklep\smazaný.jpg", "smazaný na serveru");
        File.Delete(_fx.ServerFile(@"Sklep\smazaný.jpg"));
        _fx.Synced(@"Sklep\změněný.jpg", "původní");
        _fx.OnPc(@"Sklep\změněný.jpg", "moje úprava", Recently);
        _fx.OnPc(@"Sklep\nový.jpg", "nový");
        _fx.OnPc(@"Sklep\Romány\A1.jpg", "nový v nové složce");
        List<string> before = [];
        At(OperationPoint.FolderUploadRecheck, () =>
        {
            _fx.Ws.MoveElsewhereAndLink(FullPath(_fx.ServerFolder, linked));
            before = Everything();
        });

        var summary = await _fx.UploadAsync(choose: _ => true);

        Assert.Equal((0, 4, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(before, Everything());
        var reason = Reason(FullPath(_fx.ServerFolder, linked));
        Assert.Equal(
            new[] { @"Sklep\nový.jpg", @"Sklep\Romány\A1.jpg", @"Sklep\smazaný.jpg", @"Sklep\změněný.jpg" }.Select(path => NotUploaded(path, reason)).Order(StringComparer.Ordinal),
            _fx.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).Order(StringComparer.Ordinal));
    }

    /// <summary>Somebody made a link where the window promised a new subfolder (the trial, docs/rozbor_m4b.md, 8.2, step 4).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALinkInPlaceOfANewSubfolder_GetsNothing(bool upload)
    {
        const string path = @"Nové\Schéma.pdf";
        var link = upload ? _fx.ServerFile("Nové") : _fx.PcFile("Nové");
        if (upload)
            _fx.OnPc(path, "schéma");
        else
            _fx.OnServer(path, "schéma");
        At(upload ? OperationPoint.FolderUploadFolders : OperationPoint.FolderDownloadFolders, () => _fx.Ws.MoveElsewhereAndLink(link));

        var summary = upload ? await _fx.UploadAsync() : await _fx.DownloadAsync();

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Empty(Directory.GetFiles(_fx.Ws.Elsewhere, "*", SearchOption.AllDirectories));
        Assert.Contains(upload ? NotUploaded(path, Reason(link)) : NotDownloaded(path, Reason(link)), _fx.Messages);
        Assert.Null(_fx.State.FindFolder(_fx.Folder.Id)?.Find(path));
    }

    /// <summary>Its target is gone: Windows would only say that the path was not found.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALinkThatLeadsNowhere_GetsNothing(bool upload)
    {
        const string path = @"Sklep\Romány\A1.jpg";
        var link = upload ? _fx.ServerFile("Sklep") : _fx.PcFile("Sklep");
        if (upload)
            _fx.OnPc(path, "nový");
        else
            _fx.OnServer(path, "nový");
        At(upload ? OperationPoint.FolderUploadFolders : OperationPoint.FolderDownloadFolders, () => Directory.Delete(_fx.Ws.MoveElsewhereAndLink(link)));

        var summary = upload ? await _fx.UploadAsync() : await _fx.DownloadAsync();

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Empty(Directory.GetFileSystemEntries(_fx.Ws.Elsewhere));
        Assert.Contains(upload ? NotUploaded(path, Reason(link)) : NotDownloaded(path, Reason(link)), _fx.Messages);
    }

    /// <summary>The main folder and the root folder are the paths the user gave in Settings; they may be links.</summary>
    [Fact]
    public async Task TheMainFolderAndTheRootFolder_MayBeLinks()
    {
        _fx.OnServer(@"Sklep\ze serveru.jpg", "ze serveru");
        _fx.OnPc(@"Sklep\z PC.jpg", "z PC");
        _fx.Ws.MoveElsewhereAndLink(_fx.Group.ServerRoot);
        _fx.Ws.MoveElsewhereAndLink(_fx.Group.PcRoot);

        var download = await _fx.DownloadAsync();
        var upload = await _fx.UploadAsync();

        Assert.Equal(1, download.Done);
        Assert.Equal(1, upload.Done);
        Assert.Equal("ze serveru", File.ReadAllText(_fx.PcFile(@"Sklep\ze serveru.jpg")));
        Assert.Equal("z PC", File.ReadAllText(_fx.ServerFile(@"Sklep\z PC.jpg")));
    }

    // ------------------------------------------------------------------ A link during the copy of the file

    /// <summary>After the temporary file was written, also right before the rename: the file stays as it was and the temporary file is deleted.</summary>
    [Theory]
    [InlineData(OperationPoint.FolderDownloadServerRead, false)]
    [InlineData(OperationPoint.FolderDownloadServerRead, true)]
    [InlineData(OperationPoint.FolderDownloadRename, false)]
    [InlineData(OperationPoint.FolderDownloadRename, true)]
    [InlineData(OperationPoint.FolderUploadPcRead, false)]
    [InlineData(OperationPoint.FolderUploadPcRead, true)]
    [InlineData(OperationPoint.FolderUploadRename, false)]
    [InlineData(OperationPoint.FolderUploadRename, true)]
    public async Task ALinkMadeAfterTheTemporaryFile_IsNotRenamedThrough(OperationPoint point, bool isNew)
    {
        const string path = @"Sklep\foto.jpg";
        var upload = point is OperationPoint.FolderUploadPcRead or OperationPoint.FolderUploadRename;
        var target = upload ? _fx.ServerFile(path) : _fx.PcFile(path);
        _fx.Synced(isNew ? @"Sklep\jiný.jpg" : path, "původní");
        if (upload)
            _fx.OnPc(path, "nová verze", Recently);
        else
            _fx.OnServer(path, "nová verze", Recently);
        At(point, () => _fx.Ws.MoveElsewhereAndLink(Path.GetDirectoryName(target)!));

        var summary = upload ? await _fx.UploadAsync() : await _fx.DownloadAsync();

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(!isNew, File.Exists(target));
        if (!isNew)
            Assert.Equal("původní", File.ReadAllText(target));
        var reason = Reason(Path.GetDirectoryName(target)!);
        Assert.Contains(upload ? NotUploaded(path, reason) : NotDownloaded(path, reason), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    /// <summary>
    /// The same file is already where the link leads and the temporary file went away with the folder – it looks like a
    /// rename the server did although the connection broke. It is not taken for one: the file was not uploaded.
    /// </summary>
    [Fact]
    public async Task Upload_TheSameFileWhereTheLinkLeads_IsNotASuccess()
    {
        const string path = @"Sklep\foto.jpg";
        Directory.CreateDirectory(_fx.ServerFile("Sklep"));
        _fx.OnPc(path, "foto", FolderFixture.Earlier);
        At(OperationPoint.FolderUploadRename, () =>
        {
            Directory.Move(_fx.ServerFile("Sklep"), Path.Combine(_fx.Ws.Root, "přejmenovaná"));
            TempWorkspace.WriteFile(Path.Combine(_fx.Ws.Elsewhere, "foto.jpg"), "foto", FolderFixture.Earlier);
            TempWorkspace.CreateJunction(_fx.ServerFile("Sklep"), _fx.Ws.Elsewhere);
        });

        var summary = await _fx.UploadAsync();

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Contains(NotUploaded(path, Reason(_fx.ServerFile("Sklep"))), _fx.Messages);
        Assert.Null(_fx.State.FindFolder(_fx.Folder.Id)?.Find(path));
    }

    // ------------------------------------------------------------------ It cannot be found out

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASubfolderThatCannotBeRead_IsNotWrittenInto(bool upload)
    {
        const string path = @"Sklep\foto.jpg";
        _fx.Synced(@"Sklep\jiný.jpg", "stejný");
        if (upload)
            _fx.OnPc(path, "nový");
        else
            _fx.OnServer(path, "nový");
        var before = Everything();
        var service = _fx.OperationService(freshReader: new UnreadableFolder(upload ? _fx.ServerFile("Sklep") : _fx.PcFile("Sklep")));

        var summary = upload ? await _fx.UploadAsync(service) : await _fx.DownloadAsync(service);

        Assert.Equal((0, 0, 1), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(before, Everything());
        Assert.Contains(upload ? NotUploaded(path, UnreadableFolder.Reason) : NotDownloaded(path, UnreadableFolder.Reason), _fx.Messages);
    }
}
