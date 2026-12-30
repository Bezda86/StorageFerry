// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The server or the working folders stop answering in the middle of the managed folders (M5): the rest is left out with
/// one line instead of an error for every file, what is copied is valid and the next operation copies exactly the rest.
/// The problem of one file with everything answering does not stop the others. Every test runs for the download and the
/// upload where it makes sense. All in a TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class FolderOutageTests : IDisposable
{
    private const string Folder = "Originals";

    private readonly FolderFixture _fx = new(Folder);

    public void Dispose() => _fx.Dispose();

    private static string ServerGone(LostConnection connection) =>
        TextFormat.Format(Strings.Check_ServerUnavailable, ServerSyncService.Seconds(connection.Limit));

    private string WorkingFoldersGone(LostConnection connection) => TextFormat.Format(
        _fx.Settings.WorkingFoldersOnNas ? Strings.Check_WorkingFoldersUnavailable_Nas : Strings.Check_WorkingFoldersUnavailable_Disk,
        _fx.Group.PcRoot,
        ServerSyncService.Seconds(connection.Limit));

    private static string NoAnswer(bool upload, string folders, int files, string reason) =>
        TextFormat.Format(upload ? Strings.Log_Upload_NoAnswer : Strings.Log_Download_NoAnswer, folders, files, reason);

    private static string NotCopied(bool upload, string name, string reason) =>
        TextFormat.Format(upload ? Strings.Log_FolderNotUploaded : Strings.Log_FolderNotDownloaded, Folder, name, reason);

    /// <summary>The first point of every file that is tried; its path is the copy on the PC in both directions.</summary>
    private static OperationPoint First(bool upload) => upload ? OperationPoint.FolderUploadRecheck : OperationPoint.FolderDownloadRecheck;

    private static OperationPoint Rename(bool upload) => upload ? OperationPoint.FolderUploadRename : OperationPoint.FolderDownloadRename;

    private Task<OperationSummary> TransferAsync(bool upload, ServerSyncService service) =>
        upload ? _fx.UploadAsync(service, _ => true, confirmed: true) : _fx.DownloadAsync(service, _ => true, confirmed: true);

    /// <summary>New files "foto 01.jpg", "foto 02.jpg" … on the side they are copied from; returns their names.</summary>
    private List<string> NewPhotos(bool upload, int count, string folder = Folder)
    {
        var names = Enumerable.Range(1, count).Select(number => $"foto {number:00}.jpg").ToList();
        foreach (var name in names)
            TempWorkspace.WriteFile(Path.Combine(upload ? _fx.Group.PcRoot : _fx.Group.ServerRoot, folder, name), folder + " " + name, FolderFixture.Earlier);
        return names;
    }

    /// <summary>The file on the side it is copied to.</summary>
    private string Target(bool upload, string name) => upload ? _fx.ServerFile(name) : _fx.PcFile(name);

    private List<string> PathsAt(OperationPoint point) => _fx.Points.Where(entry => entry.Point == point).Select(entry => entry.Path).ToList();

    /// <summary>The warnings and errors in the window of the log.</summary>
    private List<string> Problems() => _fx.Entries.Where(entry => entry.Level is LogLevel.Warning or LogLevel.Error).Select(entry => entry.Message).ToList();

    private static (int Done, int Skipped, int Failed) Numbers(OperationSummary summary) => (summary.Done, summary.Skipped, summary.Failed);

    // ------------------------------------------------------------------ The outage in the middle of a folder

    /// <summary>
    /// The server is gone after three files of ten: one more file is tried and one question asked, each for its limit, the
    /// window has one line, log.txt also what exactly happened, the state was saved before the question – and the next
    /// operation copies exactly the rest.
    /// </summary>
    [Theory]
    [InlineData(false, false, Outage.Hangs)]
    [InlineData(false, true, Outage.Hangs)]
    [InlineData(true, false, Outage.Hangs)]
    [InlineData(true, true, Outage.Hangs)]
    [InlineData(false, false, Outage.NetworkError)]
    [InlineData(false, true, Outage.NetworkError)]
    [InlineData(true, false, Outage.NetworkError)]
    [InlineData(true, true, Outage.NetworkError)]
    public async Task ServerStopsAnswering_TheRestIsLeftOut_AndTheNextOperationCopiesExactlyThat(bool upload, bool temporaryMode, Outage outage)
    {
        if (temporaryMode)
            _fx.UseTemporaryMode();
        var logFile = _fx.UseLogFile();
        var names = NewPhotos(upload, 10);
        using var connection = new LostConnection(_fx.Ws.Server, outage);
        int? savedBeforeTheQuestion = null;
        _fx.OnPoint = (point, path) =>
        {
            if (point == First(upload) && path.EndsWith(names[3], StringComparison.Ordinal))
                connection.Lose();
            if (point == OperationPoint.FolderRootCheck)
                savedBeforeTheQuestion ??= _fx.Saves;
        };
        var service = _fx.OperationService(freshReader: connection);

        var summary = await TransferAsync(upload, service);

        Assert.Equal((3, 7, 0), Numbers(summary));
        Assert.Equal(names.Take(4).Select(_fx.PcFile), PathsAt(First(upload)));
        Assert.Equal(2, connection.Failed);
        Assert.Equal([NoAnswer(upload, Folder, 7, ServerGone(connection))], Problems());
        var reason = outage == Outage.Hangs ? TextFormat.Format(Strings.Reason_NoProgress, 1) : LostConnection.WindowsError(64).Message;
        Assert.Contains(NotCopied(upload, names[3], reason), File.ReadAllText(logFile), StringComparison.Ordinal);
        Assert.Equal(names.Take(3), _fx.State.FindFolder(_fx.Folder.Id)!.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(1, savedBeforeTheQuestion);
        Assert.All(names, name => Assert.Equal(names.IndexOf(name) < 3, File.Exists(Target(upload, name))));
        Assert.Empty(_fx.TempFilesLeft());

        connection.Restore();
        _fx.OnPoint = null;
        _fx.Points.Clear();
        summary = await TransferAsync(upload, service);

        Assert.Equal((7, 0, 0), Numbers(summary));
        Assert.Equal(names.Skip(3).Select(name => Target(upload, name)), PathsAt(Rename(upload)));
    }

    /// <summary>
    /// The working folders are gone: the disk of the PC is not connected or, in the temporary mode, the NAS does not
    /// answer. Then no error comes at all – the copies look missing, or open by an unknown user –, and still the rest is
    /// left out.
    /// </summary>
    [Theory]
    [InlineData(false, false, Outage.DiskGone)]
    [InlineData(true, false, Outage.DiskGone)]
    [InlineData(false, true, Outage.NetworkError)]
    [InlineData(true, true, Outage.NetworkError)]
    [InlineData(false, true, Outage.Hangs)]
    [InlineData(true, true, Outage.Hangs)]
    public async Task WorkingFoldersStopAnswering_TheRestIsLeftOut(bool upload, bool temporaryMode, Outage outage)
    {
        if (temporaryMode)
            _fx.UseTemporaryMode();
        var names = _fx.SyncedPhotos(10);
        if (upload)
            _fx.OverwrittenOnPc(names);
        else
            _fx.OverwrittenOnServer(names);
        using var connection = new LostConnection(temporaryMode ? _fx.Ws.Nas : _fx.Ws.Pc, outage);
        _fx.OnPoint = (point, path) =>
        {
            if (point == First(upload) && path.EndsWith(names[3], StringComparison.Ordinal))
                connection.Lose();
        };

        var summary = await TransferAsync(upload, _fx.OperationService(freshReader: connection));

        Assert.Equal((3, 7, 0), Numbers(summary));
        Assert.Equal(names.Take(4).Select(_fx.PcFile), PathsAt(First(upload)));
        Assert.InRange(connection.Failed, 2, 3);
        Assert.Equal([NoAnswer(upload, Folder, 7, WorkingFoldersGone(connection))], Problems());
        Assert.Empty(_fx.TempFilesLeft());
    }

    /// <summary>
    /// Wherever in the fourth file the server goes away: a file not finished is not on the other side and leaves no
    /// temporary file; with the rename behind it, it is copied and the next one is where the operation finds out.
    /// </summary>
    [Theory]
    [InlineData(false, OperationPoint.FolderDownloadReadServer, 3)]
    [InlineData(false, OperationPoint.FolderDownloadServerRead, 3)]
    [InlineData(false, OperationPoint.FolderDownloadBaseline, 4)]
    [InlineData(true, OperationPoint.FolderUploadReadPc, 3)]
    [InlineData(true, OperationPoint.FolderUploadFinalCheck, 3)]
    [InlineData(true, OperationPoint.FolderUploadRename, 3)]
    [InlineData(true, OperationPoint.FolderUploadBaseline, 4)]
    public async Task ServerGoneAnywhereInAFile_TheRestIsLeftOut(bool upload, OperationPoint place, int copied)
    {
        var names = NewPhotos(upload, 10);
        using var connection = new LostConnection(_fx.Ws.Server, Outage.NetworkError);
        _fx.OnPoint = (point, path) =>
        {
            if (point == place && path.Contains(names[3], StringComparison.Ordinal))
                connection.Lose();
        };

        var summary = await TransferAsync(upload, _fx.OperationService(freshReader: connection));

        Assert.Equal((copied, 10 - copied, 0), Numbers(summary));
        Assert.Equal(names.Take(copied + 1).Select(_fx.PcFile), PathsAt(First(upload)));
        Assert.Equal([NoAnswer(upload, Folder, 10 - copied, ServerGone(connection))], Problems());
        Assert.All(names, name => Assert.Equal(names.IndexOf(name) < copied, File.Exists(Target(upload, name))));
        Assert.Empty(_fx.TempFilesLeft());
    }

    /// <summary>The outage at the very last file of the last folder: nothing else is left to try and the line says one file.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutageAtTheLastFileOfTheLastFolder_ReportsOneFile(bool upload)
    {
        _fx.AddFolder("Labels");
        NewPhotos(upload, 2);
        var icons = NewPhotos(upload, 2, "Labels");
        using var connection = new LostConnection(_fx.Ws.Server, Outage.NetworkError);
        _fx.OnPoint = (point, path) =>
        {
            if (point == First(upload) && path.EndsWith(Path.Combine("Labels", icons[1]), StringComparison.Ordinal))
                connection.Lose();
        };

        var summary = await TransferAsync(upload, _fx.OperationService(freshReader: connection));

        Assert.Equal((3, 1, 0), Numbers(summary));
        Assert.Equal(4, PathsAt(First(upload)).Count);
        Assert.Equal([NoAnswer(upload, "Labels", 1, ServerGone(connection))], Problems());
    }

    /// <summary>What does not depend on the server is reported after an outage too: files that could not be chosen and files deleted on one side.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AfterAnOutage_ConflictsAndDeletedFilesAreStillReported(bool upload)
    {
        _fx.Synced("konflikt.jpg", "původní");
        _fx.OnServer("konflikt.jpg", "kolega", FolderFixture.Earlier.AddHours(1));
        _fx.OnPc("konflikt.jpg", "moje, delší", FolderFixture.Earlier.AddHours(2));
        _fx.Synced("smazaný.jpg", "smazaný");
        File.Delete(_fx.PcFile("smazaný.jpg"));
        NewPhotos(upload, 2);
        using var connection = new LostConnection(_fx.Ws.Server, Outage.NetworkError);
        _fx.OnPoint = (point, _) =>
        {
            if (point == First(upload))
                connection.Lose();
        };
        var service = _fx.OperationService(freshReader: connection);

        var summary = upload ? await _fx.UploadAsync(service) : await _fx.DownloadAsync(service);

        Assert.Equal((0, 3, 0), Numbers(summary));
        Assert.Equal(2, Problems().Count);
        Assert.StartsWith(NotCopied(upload, "konflikt.jpg", string.Empty), Problems()[0], StringComparison.Ordinal);
        Assert.Equal(NoAnswer(upload, Folder, 2, ServerGone(connection)), Problems()[1]);
        Assert.Contains(TextFormat.Format(Strings.Log_FolderDeletedOnPc, Folder, 1), _fx.Messages);
    }

    // ------------------------------------------------------------------ The other folders of the operation

    /// <summary>The folders after the outage are not tried and nobody is asked again; one line has them all with their files.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherFolderAfterTheOutage_IsNotTried_AndIsInTheSameLine(bool upload)
    {
        _fx.AddFolder("Labels");
        var names = NewPhotos(upload, 3);
        NewPhotos(upload, 4, "Labels");
        using var connection = new LostConnection(_fx.Ws.Server, Outage.NetworkError);
        _fx.OnPoint = (point, path) =>
        {
            if (point == First(upload) && path.EndsWith(names[1], StringComparison.Ordinal))
                connection.Lose();
        };

        var summary = await TransferAsync(upload, _fx.OperationService(freshReader: connection));

        Assert.Equal((1, 6, 0), Numbers(summary));
        Assert.Equal(names.Take(2).Select(_fx.PcFile), PathsAt(First(upload)));
        Assert.Equal(2, connection.Failed);
        Assert.Equal([NoAnswer(upload, "Originals, Labels", 6, ServerGone(connection))], Problems());
    }

    /// <summary>The server is silent before the first file already: it is asked once, not once for every folder, and one line has all of them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServerSilentFromTheStart_IsAskedOnce_AndHasOneLine(bool upload)
    {
        _fx.AddFolder("Labels");
        NewPhotos(upload, 3);
        NewPhotos(upload, 4, "Labels");
        using var connection = new LostConnection(LostConnection.AnotherServer, Outage.NetworkError);

        var summary = await TransferAsync(upload, _fx.OperationService(freshReader: connection), onAnotherServer: _ => true);

        Assert.Equal((0, 7, 0), Numbers(summary));
        Assert.Empty(PathsAt(First(upload)));
        Assert.Equal(1, connection.Failed);
        Assert.Equal([NoAnswer(upload, "Originals, Labels", 7, ServerGone(connection))], Problems());
    }

    /// <summary>Only what does not answer is left out: a folder on another server is copied, and the progress goes on with the right numbers.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFolderOnAServerThatAnswers_IsCopied(bool upload)
    {
        _fx.AddFolder("Labels");
        NewPhotos(upload, 3);
        NewPhotos(upload, 4, "Labels");
        using var connection = new LostConnection(LostConnection.AnotherServer, Outage.NetworkError);
        var progress = new List<OperationProgress>();

        var summary = await TransferAsync(upload, _fx.OperationService(freshReader: connection), onAnotherServer: name => name == Folder, new DirectProgress<OperationProgress>(progress.Add));

        Assert.Equal((4, 3, 0), Numbers(summary));
        Assert.Equal([NoAnswer(upload, Folder, 3, ServerGone(connection))], Problems());
        Assert.Equal(
            Enumerable.Range(4, 4).Select(number => new OperationProgress(number, OperationPhase.Working, "Labels")),
            progress.Where(step => step.Phase == OperationPhase.Working));
    }

    /// <summary>
    /// The number in the line are the files the window offered: those that would only get their baseline are not counted –
    /// unless the folder has nothing else, otherwise it would be left out silently.
    /// </summary>
    [Fact]
    public async Task FilesThatOnlyGetTheirBaseline_AreCountedOnlyWhenThereIsNothingElse()
    {
        _fx.AddFolder("Labels");
        NewPhotos(upload: false, 3);
        _fx.OnPc("foto 01.jpg", "Originals foto 01.jpg");
        _fx.OnPc("foto 02.jpg", "Originals foto 02.jpg");
        NewPhotos(upload: false, 2, "Labels");
        NewPhotos(upload: true, 2, "Labels");
        using var connection = new LostConnection(LostConnection.AnotherServer, Outage.NetworkError);

        var summary = await TransferAsync(upload: false, _fx.OperationService(freshReader: connection), onAnotherServer: _ => true);

        Assert.Equal((0, 1 + 2, 0), Numbers(summary));
        Assert.Equal([NoAnswer(upload: false, "Originals, Labels", 3, ServerGone(connection))], Problems());
    }

    // ------------------------------------------------------------------ Everything answers: only the one file is not copied

    /// <summary>An error of one file with the server and the PC answering – also a limit that ran out – does not stop the others, as before.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnErrorOfOneFile_WithEverythingAnswering_DoesNotStopTheOthers(bool upload, bool timeout)
    {
        var names = NewPhotos(upload, 4);
        _fx.OnPoint = (point, path) =>
        {
            if (point == First(upload) && path.EndsWith(names[1], StringComparison.Ordinal))
                throw timeout ? new TimeoutException() : LostConnection.WindowsError(64);
        };

        var summary = await TransferAsync(upload, _fx.OperationService());

        Assert.Equal((3, 0, 1), Numbers(summary));
        Assert.Equal([NotCopied(upload, names[1], timeout ? TextFormat.Format(Strings.Reason_NoProgress, 5) : LostConnection.WindowsError(64).Message)], Problems());
        Assert.Equal(names.Where(name => name != names[1]), _fx.State.FindFolder(_fx.Folder.Id)!.Files.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The root answers "access denied": the user may work in a folder of the server without the right to list the shared
    /// folder above it. It answers, so a file with an error does not stop the others.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARootThatDeniesAccess_Answers(bool upload)
    {
        var names = NewPhotos(upload, 4);
        _fx.OnPoint = (point, path) =>
        {
            if (point == First(upload) && path.EndsWith(names[1], StringComparison.Ordinal))
                throw new TimeoutException();
        };
        var reader = new RootReader(() => throw new UnauthorizedAccessException("Access to the path is denied."));

        var summary = await TransferAsync(upload, _fx.OperationService(freshReader: reader));

        Assert.Equal((3, 0, 1), Numbers(summary));
        Assert.Equal(2, reader.Asked);
        Assert.Equal([_fx.Group.PcRoot, _fx.ServerFolder], PathsAt(OperationPoint.FolderRootCheck));
    }

    /// <summary>Which errors of Windows at the root mean that the server, the network or the disk is gone; any other one came from the root itself.</summary>
    [Theory]
    [InlineData(21, true)] // ERROR_NOT_READY
    [InlineData(53, true)] // ERROR_BAD_NETPATH
    [InlineData(59, true)] // ERROR_UNEXP_NET_ERR
    [InlineData(64, true)] // ERROR_NETNAME_DELETED
    [InlineData(67, true)] // ERROR_BAD_NET_NAME
    [InlineData(121, true)] // ERROR_SEM_TIMEOUT
    [InlineData(1167, true)] // ERROR_DEVICE_NOT_CONNECTED
    [InlineData(1222, true)] // ERROR_NO_NETWORK
    [InlineData(1231, true)] // ERROR_NETWORK_UNREACHABLE
    [InlineData(1236, true)] // ERROR_CONNECTION_ABORTED
    [InlineData(1256, true)] // ERROR_HOST_DOWN
    [InlineData(32, false)] // ERROR_SHARING_VIOLATION
    [InlineData(65, false)] // ERROR_NETWORK_ACCESS_DENIED
    [InlineData(71, false)] // ERROR_REQ_NOT_ACCEP
    [InlineData(1326, false)] // ERROR_LOGON_FAILURE
    public async Task AnErrorOfTheRoot_IsAnOutage_OnlyWhenTheNetworkOrTheDiskIsGone(int error, bool outage)
    {
        var names = NewPhotos(upload: false, 4);
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.FolderDownloadRecheck && path.EndsWith(names[1], StringComparison.Ordinal))
                throw new TimeoutException();
        };
        var reader = new RootReader(() => throw LostConnection.WindowsError(error));

        var summary = await _fx.DownloadAsync(_fx.OperationService(freshReader: reader));

        Assert.Equal(outage ? (1, 3, 0) : (3, 0, 1), Numbers(summary));
    }

    /// <summary>A write that StorageFerry itself refused – here through a link – says nothing about the connection: nobody is asked.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusedWrite_AsksNobody(bool upload)
    {
        NewPhotos(upload, 2);
        NewPhotos(upload, 1, Path.Combine(Folder, "Romány"));
        _fx.OnPoint = (point, path) =>
        {
            var linked = Path.Combine(upload ? _fx.ServerFolder : _fx.PcFolder, "Romány");
            if (point == First(upload) && path.Contains("Romány", StringComparison.Ordinal) && !Directory.Exists(linked))
                TempWorkspace.CreateJunction(linked, Path.Combine(_fx.Ws.Root, "elsewhere"));
            else if (point == First(upload) && path.Contains("Romány", StringComparison.Ordinal))
                _fx.Ws.MoveElsewhereAndLink(linked);
        };

        var summary = await TransferAsync(upload, _fx.OperationService());

        Assert.Equal((2, 1, 0), Numbers(summary));
        Assert.Empty(PathsAt(OperationPoint.FolderRootCheck));
    }

    // ------------------------------------------------------------------ The preparation of the download (docs/rozbor_m5.md, 14, question 11)

    /// <summary>
    /// Before the window of the download opens, the content of the files Not compared – the same size, another time, no
    /// baseline – is read on both sides. The server is gone after three of ten: one more file is read and one question
    /// asked, each for its limit, the folder is grey with the reason and the log gets the server once. When it answers
    /// again, all ten are compared.
    /// </summary>
    [Theory]
    [InlineData(false, Outage.Hangs)]
    [InlineData(true, Outage.Hangs)]
    [InlineData(false, Outage.NetworkError)]
    [InlineData(true, Outage.NetworkError)]
    public async Task ServerStopsAnsweringWhileTheContentIsCompared_TheRestIsNotRead(bool temporaryMode, Outage outage)
    {
        if (temporaryMode)
            _fx.UseTemporaryMode();
        _fx.NotCompared(10);
        using var connection = new LostConnection(_fx.Ws.Server, outage);
        var content = new ComparedContent(connection, _fx.ServerFolder, loseAfter: 3);
        var service = _fx.OperationService(content, connection);

        var plan = await PrepareDownloadAsync(service);

        var folder = Assert.Single(plan.Folders);
        Assert.Equal((ServerGone(connection), 0), (folder.Blocked, folder.Files.Count));
        Assert.Equal(4, content.Read);
        Assert.Equal(2, connection.Failed);
        Assert.Equal([new UnavailableRoot(RootOf(_fx.Ws.Server), RootPlace.Server, StoppedAnswering: false)], plan.Round.UnavailableRoots);

        connection.Restore();
        content.LoseAfter = int.MaxValue;
        plan = await PrepareDownloadAsync(service);

        folder = Assert.Single(plan.Folders);
        Assert.Null(folder.Blocked);
        Assert.Equal(10, folder.Count(FolderDownloadAction.Baseline));
        Assert.Empty(plan.Round.UnavailableRoots);
    }

    /// <summary>The same with the working folders gone while the content is compared: the disk of the PC, in the temporary mode the NAS.</summary>
    [Theory]
    [InlineData(false, Outage.DiskGone)]
    [InlineData(true, Outage.NetworkError)]
    [InlineData(true, Outage.Hangs)]
    public async Task WorkingFoldersStopAnsweringWhileTheContentIsCompared_TheRestIsNotRead(bool temporaryMode, Outage outage)
    {
        if (temporaryMode)
            _fx.UseTemporaryMode();
        _fx.NotCompared(10);
        using var connection = new LostConnection(temporaryMode ? _fx.Ws.Nas : _fx.Ws.Pc, outage);
        var content = new ComparedContent(connection, _fx.PcFolder, loseAfter: 3);

        var plan = await PrepareDownloadAsync(_fx.OperationService(content, connection));

        var folder = Assert.Single(plan.Folders);
        Assert.Equal((WorkingFoldersGone(connection), 0), (folder.Blocked, folder.Files.Count));
        Assert.Equal(4, content.Read);
        Assert.Equal(2, connection.Failed);
        Assert.Equal([new UnavailableRoot(RootOf(_fx.Group.PcRoot), RootPlace.WorkingFolders, StoppedAnswering: false)], plan.Round.UnavailableRoots);
    }

    /// <summary>The folders after the outage are grey with the same reason: their content is not read and nobody is asked again.</summary>
    [Fact]
    public async Task AnotherFolderAfterTheOutage_IsNotComparedEither()
    {
        _fx.AddFolder("Labels");
        _fx.NotCompared(3);
        _fx.NotCompared(4, "Labels");
        using var connection = new LostConnection(_fx.Ws.Server, Outage.NetworkError);
        var content = new ComparedContent(connection, _fx.Group.ServerRoot, loseAfter: 1);

        var plan = await PrepareDownloadAsync(_fx.OperationService(content, connection));

        Assert.Equal(["Originals", "Labels"], plan.Folders.Select(folder => folder.Item.Name));
        Assert.All(plan.Folders, folder => Assert.Equal(ServerGone(connection), folder.Blocked));
        Assert.Equal(2, content.Read);
        Assert.Equal(2, connection.Failed);
        Assert.Single(plan.Round.UnavailableRoots);
    }

    /// <summary>Only what does not answer is left out: the content of a folder on another server is compared.</summary>
    [Fact]
    public async Task AFolderOnAServerThatAnswers_IsCompared()
    {
        var labels = _fx.AddFolder("Labels");
        _fx.NotCompared(2);
        _fx.NotCompared(2, "Labels");
        using var connection = new LostConnection(LostConnection.AnotherServer, Outage.NetworkError);
        var away = new FolderGroup { Name = "Jinde", ServerRoot = LostConnection.AnotherServer + @"\UKÁZKA 1", PcRoot = _fx.Group.PcRoot };
        var names = _fx.Settings.EffectiveFolderNames;
        FolderCheckItem[] folders = [new(away, _fx.Folder, names, false), new(_fx.Group, labels, names, false)];
        var service = _fx.OperationService(new MovedServer(connection, LostConnection.AnotherServer, _fx.Ws.Server), connection, exists: path => !path.StartsWith(LostConnection.AnotherServer, StringComparison.Ordinal) ? Directory.Exists(path) : true);

        var plan = await service.PlanDownloadAsync([], folders, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(ServerGone(connection), plan.Folders[0].Blocked);
        Assert.Null(plan.Folders[1].Blocked);
        Assert.Equal(2, plan.Folders[1].Count(FolderDownloadAction.Baseline));
        Assert.Equal([new UnavailableRoot(RootOf(LostConnection.AnotherServer + @"\UKÁZKA 1"), RootPlace.Server, StoppedAnswering: false)], plan.Round.UnavailableRoots);
    }

    /// <summary>The content of one file cannot be read – also a limit that ran out – and everything answers: only that file is grey, the others are compared, as before.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContentOfOneFileThatCannotBeRead_WithEverythingAnswering_DoesNotStopTheOthers(bool timeout)
    {
        var names = _fx.NotCompared(4);
        Exception error = timeout ? new TimeoutException("limit") : LostConnection.WindowsError(64);
        using var reader = new HangingCheckReader();
        reader.Fail(_fx.ServerFile(names[1]), error);

        var plan = await PrepareDownloadAsync(_fx.OperationService(reader));

        var folder = Assert.Single(plan.Folders);
        Assert.Null(folder.Blocked);
        Assert.Equal(3, folder.Count(FolderDownloadAction.Baseline));
        var blocked = Assert.Single(folder.Files, file => file.Action == FolderDownloadAction.Blocked);
        Assert.Equal((names[1], TextFormat.Format(Strings.Check_Error, error.Message)), (blocked.RelativePath, blocked.Blocked));
        Assert.Equal([_fx.Group.PcRoot, _fx.ServerFolder], PathsAt(OperationPoint.FolderRootCheck));
        Assert.Empty(plan.Round.UnavailableRoots);
    }

    // ------------------------------------------------------------------ The rename on the server and the temporary file that stays

    /// <summary>
    /// The connection breaks right in the rename and the server – for the download of the temporary mode the NAS – has
    /// renamed: the operation cannot know it and reports the file as not copied. The whole new version is there, so the
    /// next check finds the same file on both sides and the next operation does not offer it.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ConnectionLostInTheRename_TheOtherSideMayHaveTheNewVersion_AndItIsNotOfferedAgain(bool upload, bool changed)
    {
        const string Name = "Román A1.jpg";
        if (!upload)
            _fx.UseTemporaryMode();
        if (changed)
            _fx.Synced(Name, "původní");
        TempWorkspace.WriteFile(upload ? _fx.PcFile(Name) : _fx.ServerFile(Name), "nová verze", FolderFixture.Earlier.AddHours(1));
        using var connection = new LostConnection(upload ? _fx.Ws.Server : _fx.Ws.Nas, Outage.NetworkError);
        _fx.OnPoint = (point, path) =>
        {
            if (point != Rename(upload))
                return;
            File.Move(Assert.Single(_fx.TempFilesLeft()), path, overwrite: true);
            connection.Lose();
        };
        var service = _fx.OperationService(freshReader: connection);

        var summary = await TransferAsync(upload, service);

        Assert.Equal((0, 1, 0), Numbers(summary));
        Assert.Equal([NoAnswer(upload, Folder, 1, upload ? ServerGone(connection) : WorkingFoldersGone(connection))], Problems());
        Assert.Equal("nová verze", File.ReadAllText(Target(upload, Name)));
        Assert.Empty(_fx.TempFilesLeft());

        connection.Restore();
        _fx.OnPoint = null;
        var file = Assert.Single((await _fx.CheckAsync()).Files);
        Assert.Equal((FolderFileState.Unchanged, true), (file.State, file.NeedsBaseline));
        Assert.Null(await _fx.PlanUploadAsync(service));
        Assert.Equal(FolderDownloadAction.Baseline, Assert.Single((await _fx.PlanDownloadAsync(service)).Files).Action);
    }

    /// <summary>
    /// The write of a temporary file ends in an error and the file cannot be deleted either – with the connection gone it
    /// cannot be reached. The log says where it is, so the user can delete it; the check would report it later.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATemporaryFileThatCannotBeDeleted_IsInTheLog(bool upload)
    {
        const string Name = "Román A1.jpg";
        TempWorkspace.MarkFromInternet(upload ? _fx.OnPc(Name, "obsah") : _fx.OnServer(Name, "obsah"));
        using var held = new HeldTemp();
        _fx.OnPoint = held.At;

        var summary = await TransferAsync(upload, _fx.OperationService());

        Assert.Equal((0, 0, 1), Numbers(summary));
        Assert.Equal(Path.GetDirectoryName(Target(upload, Name)), Path.GetDirectoryName(held.Path));
        Assert.Contains(TextFormat.Format(Strings.Log_TempNotDeleted, held.Path), Problems());
        Assert.Equal([held.Path], _fx.TempFilesLeft());
    }

    /// <summary>The same for the managed files: the first copy of the upload next to its target on the server.</summary>
    [Fact]
    public async Task ATemporaryFileOfAManagedFile_IsInTheLogToo()
    {
        const string Name = "Stav sklepu.ods";
        using var fx = new OperationFixture(Name);
        fx.Downloaded(Name);
        TempWorkspace.WriteFile(fx.WorkingFile(Name), "moje úprava", DateTime.UtcNow.AddMinutes(-5));
        TempWorkspace.MarkFromInternet(fx.WorkingFile(Name));
        using var held = new HeldTemp(under: fx.Ws.Server);
        fx.OnPoint = held.At;

        var summary = await fx.UploadAsync();

        Assert.Equal((0, 0, 1), Numbers(summary));
        Assert.StartsWith(fx.Group.ServerRoot, held.Path, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(TextFormat.Format(Strings.Log_TempNotDeleted, held.Path), fx.Messages);
    }

    /// <summary>The same in the synchronization to the NAS.</summary>
    [Fact]
    public async Task ATemporaryFileOnTheNas_IsInTheLogToo()
    {
        using var fx = new NasFixture();
        fx.AddFolder();
        fx.OnPc(@"Originals\Román A1.jpg", "obsah");
        TempWorkspace.MarkFromInternet(fx.Pc("Originals", "Román A1.jpg"));
        using var held = new HeldTemp();
        fx.OnPoint = held.At;

        await fx.SyncAsync();

        Assert.Equal(fx.Nas("Originals"), Path.GetDirectoryName(held.Path));
        Assert.Contains(TextFormat.Format(Strings.Log_TempNotDeleted, held.Path), fx.Messages);
    }

    // ------------------------------------------------------------------ Support

    private static string RootOf(string path) => ReachabilityCache.RootOf(path)!;

    private Task<DownloadPlan> PrepareDownloadAsync(ServerSyncService service) =>
        service.PlanDownloadAsync([], _fx.Folders, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>The disk for the check, where the shared folder of another server lies in a folder of the workspace; only the content comes from the connection.</summary>
    private sealed class MovedServer(LostConnection connection, string server, string folder) : DiskCheckReader
    {
        public override string ComputeHash(string path) => connection.ComputeHash(path);

        protected override string OnDisk(string path) =>
            path.StartsWith(server, StringComparison.OrdinalIgnoreCase) ? folder + path[server.Length..] : path;
    }

    /// <summary>
    /// The operation with all files of its folders, the chosen folders moved to <see cref="LostConnection.AnotherServer"/>
    /// after the preparation – only by their paths, nothing is looked for in the network.
    /// </summary>
    private async Task<OperationSummary> TransferAsync(bool upload, ServerSyncService service, Func<string, bool> onAnotherServer, IProgress<OperationProgress>? progress = null)
    {
        if (upload)
        {
            var plan = await _fx.PrepareUploadAsync(service);
            var folders = plan.Folders.Select(folder => new FolderUploadItem { Item = Moved(folder.Item), Check = folder.Check, Files = folder.Files });
            return await _fx.ExecuteUploadAsync(service, folders, plan.PreparedAtUtc, _ => true, progress);
        }
        else
        {
            var plan = await service.PlanDownloadAsync([], _fx.Folders, _fx.State, cancellationToken: TestContext.Current.CancellationToken);
            var folders = plan.Folders.Select(folder => new FolderDownloadItem { Item = Moved(folder.Item), Check = folder.Check, Files = folder.Files });
            return await _fx.ExecuteDownloadAsync(service, folders, _ => true, progress: progress);
        }

        FolderCheckItem Moved(FolderCheckItem item) => onAnotherServer(item.Name)
            ? new FolderCheckItem(new FolderGroup { Name = item.Group.Name, ServerRoot = LostConnection.AnotherServer + @"\UKÁZKA 1", PcRoot = item.Group.PcRoot }, item.Folder, item.Names, item.WorkingFoldersOnNas)
            : item;
    }

    /// <summary>The disk, but its root – asked whether it still answers – answers what the test says.</summary>
    private sealed class RootReader(Func<FileAttributes?> root) : IFreshReader
    {
        private readonly FileSystemFreshReader _disk = new();
        private int _asked;

        public int Asked => _asked;

        public FileFacts ReadFacts(string path) => _disk.ReadFacts(path);

        public FoundLock? FindLock(string filePath) => _disk.FindLock(filePath);

        public FileAttributes? ReadFolderAttributes(string folder)
        {
            if (Path.GetDirectoryName(folder) is not null)
                return _disk.ReadFolderAttributes(folder);
            Interlocked.Increment(ref _asked);
            return root();
        }

        public int? ReadInternetZone(string path) => _disk.ReadInternetZone(path);
    }

    /// <summary>
    /// The write of a temporary file stops and the file cannot be deleted: the test holds it open, as a broken connection
    /// would. The mark "file from the internet" is the step of the write where the tests can step in.
    /// </summary>
    private sealed class HeldTemp(string? under = null) : IDisposable
    {
        private FileStream? _held;

        public string Path => _held?.Name ?? throw new InvalidOperationException("No temporary file was written.");

        public void At(OperationPoint point, string path)
        {
            if (point != OperationPoint.InternetMark || _held is not null || (under is not null && !path.StartsWith(under, StringComparison.OrdinalIgnoreCase)))
                return;
            _held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            throw new NoProgressException(path, TimeSpan.FromSeconds(30));
        }

        public void Dispose() => _held?.Dispose();
    }
}
