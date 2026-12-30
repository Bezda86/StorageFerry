// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Links in place of the folders of the managed files (CLAUDE.md, rule 10; docs/rozbor_m4b.md, 3 and 7): the download and
/// the upload write, create and move nothing through them, and the log says why. In these tests a link appears after the
/// window was confirmed, or the writer is asked directly – nothing but the writers stops it then. The links are real
/// junctions, in the workspace only (CLAUDE.md, rule 8).
/// </summary>
public sealed class FileLinkTests : IDisposable
{
    private const string Name = "Stav sklepu.ods";
    private const string DisplayName = "Stav sklepu";

    /// <summary>The folder Backup on the server; the other names are folders on the PC.</summary>
    private const string ServerBackup = "Backup on the server";

    private readonly OperationFixture _fx = new(Name);

    public void Dispose() => _fx.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static int LastYear => DateTime.Now.Year - 1;

    private static DateTime Recently => DateTime.UtcNow.AddMinutes(-5);

    private CheckItem Item => _fx.Items.Single();

    private string FolderOf(string place) => place == ServerBackup ? _fx.ServerBackupFolder : Path.Combine(_fx.Group.PcRoot, place);

    private static string Reason(string folder) => TextFormat.Format(Strings.Reason_FolderIsLink, folder);

    private static string NotDownloaded(string reason) => "Warning: " + TextFormat.Format(Strings.Log_Download_Skipped, DisplayName, reason);

    private static string NotUploaded(string reason) => "Warning: " + TextFormat.Format(Strings.Log_Upload_Skipped, DisplayName, reason);

    private IEnumerable<string> LogLines => _fx.Entries.Select(entry => $"{entry.Level}: {entry.Message}");

    /// <summary>Everything in the workspace, wherever a link leads.</summary>
    private List<string> Everything() => _fx.Ws.DetailedSnapshot(_fx.Ws.Root);

    private void UseMode(bool temporaryMode)
    {
        if (temporaryMode)
            _fx.UseTemporaryMode();
    }

    /// <summary>What somebody does when the operation comes to the point for the first time.</summary>
    private void At(OperationPoint point, Action action, string? under = null)
    {
        var done = false;
        _fx.OnPoint = (now, path) =>
        {
            if (done || now != point || (under is not null && !path.StartsWith(under, StringComparison.OrdinalIgnoreCase)))
                return;
            done = true;
            action();
        };
    }

    /// <summary>Downloaded earlier, then saved again by a colleague; an old foreign file in the folder.</summary>
    private void ChangedOnServer(string folderWithForeignFile)
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(_fx.ServerFile(Name), "kolega doplnil", Recently);
        ForeignFileIn(folderWithForeignFile);
    }

    private void ModifiedOnPc(string folderWithForeignFile)
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(_fx.WorkingFile(Name), "moje úprava", Recently);
        ForeignFileIn(folderWithForeignFile);
    }

    /// <summary>From an earlier year: the yearly move would take it.</summary>
    private void ForeignFileIn(string folder) =>
        TempWorkspace.WriteFile(Path.Combine(FolderOf(folder), "Cizí 2024-02-01-10-00.ods"), "cizí", new DateTime(2024, 2, 1, 9, 0, 0, DateTimeKind.Utc));

    // ------------------------------------------------------------------ A link after the confirmation (docs/rozbor_m4b.md, 3)

    /// <summary>The version from the server is saved to Backup with every download, so no link among the four folders lets the file through.</summary>
    [Theory]
    [InlineData("Current", false)]
    [InlineData("Working", false)]
    [InlineData("Backup", false)]
    [InlineData("Archive", false)]
    [InlineData("Current", true)]
    [InlineData("Working", true)]
    [InlineData("Backup", true)]
    [InlineData("Archive", true)]
    public async Task Download_WritesNothingThroughALink(string linked, bool temporaryMode)
    {
        UseMode(temporaryMode);
        ChangedOnServer(linked);
        List<string> before = [];
        At(OperationPoint.DownloadRecheck, () =>
        {
            _fx.Ws.MoveElsewhereAndLink(FolderOf(linked));
            before = Everything();
        });

        var summary = await _fx.DownloadAsync();

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(before, Everything());
        Assert.Equal(new[] { NotDownloaded(Reason(FolderOf(linked))) }, LogLines);
        Assert.Equal(0, _fx.Saves);
    }

    [Theory]
    [InlineData(ServerBackup, false)]
    [InlineData("Backup", false)]
    [InlineData("Archive", false)]
    [InlineData("Current", false)]
    [InlineData(ServerBackup, true)]
    [InlineData("Backup", true)]
    [InlineData("Archive", true)]
    [InlineData("Current", true)]
    public async Task Upload_WritesNothingThroughALink(string linked, bool temporaryMode)
    {
        UseMode(temporaryMode);
        ModifiedOnPc(linked);
        List<string> before = [];
        At(OperationPoint.UploadSnapshot, () =>
        {
            _fx.Ws.MoveElsewhereAndLink(FolderOf(linked));
            before = Everything();
        });

        var summary = await _fx.UploadAsync();

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(before, Everything());
        Assert.Equal(new[] { NotUploaded(Reason(FolderOf(linked))) }, LogLines);
        Assert.Equal(0, _fx.Saves);
    }

    /// <summary>Working is only read by the upload.</summary>
    [Fact]
    public async Task Upload_ReadsWorkingThroughALink()
    {
        ModifiedOnPc("Working");
        var target = _fx.Ws.MoveElsewhereAndLink(FolderOf("Working"));
        var before = _fx.Ws.DetailedSnapshot(target);

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal("moje úprava", File.ReadAllText(_fx.ServerFile(Name)));
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(target));
    }

    /// <summary>A file that is not on the server yet has no previous version to save there.</summary>
    [Fact]
    public async Task Upload_ANewFile_NeedsNoBackupOnTheServer()
    {
        File.Delete(_fx.ServerFile(Name));
        TempWorkspace.WriteFile(_fx.WorkingFile(Name), "nový seznam", Recently);
        ForeignFileIn(ServerBackup);
        var target = _fx.Ws.MoveElsewhereAndLink(_fx.ServerBackupFolder);
        var before = _fx.Ws.DetailedSnapshot(target);

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal("nový seznam", File.ReadAllText(_fx.ServerFile(Name)));
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(target));
    }

    /// <summary>The main folder and the root folder are the paths the user gave in Settings; they may be links.</summary>
    [Fact]
    public async Task TheMainFolderAndTheRootFolder_MayBeLinks()
    {
        ChangedOnServer("Backup");
        var server = _fx.Ws.MoveElsewhereAndLink(_fx.Group.ServerRoot);
        var pc = _fx.Ws.MoveElsewhereAndLink(_fx.Group.PcRoot);

        var download = await _fx.DownloadAsync();
        TempWorkspace.WriteFile(_fx.WorkingFile(Name), "moje úprava", DateTime.UtcNow);
        var upload = await _fx.UploadAsync();

        Assert.Equal(1, download.Done);
        Assert.Equal(1, upload.Done);
        Assert.Equal("moje úprava", File.ReadAllText(Path.Combine(server, Name)));
        Assert.Equal("moje úprava", File.ReadAllText(Path.Combine(pc, "Current", Name)));
        Assert.Contains("kolega doplnil", Directory.GetFiles(Path.Combine(server, "Backup")).Select(File.ReadAllText));
    }

    // ------------------------------------------------------------------ A link during the operation

    /// <summary>What was saved to Backup before stays; the copy, the working copy and the baseline are as they were.</summary>
    [Theory]
    [InlineData(OperationPoint.DownloadBackupServerVersion, "Backup")]
    [InlineData(OperationPoint.DownloadReplaceCurrent, "Current")]
    public async Task Download_ALinkMadeMeanwhile_SkipsTheFile(OperationPoint point, string linked)
    {
        ChangedOnServer(linked);
        List<string> before = [];
        At(point, () =>
        {
            _fx.Ws.MoveElsewhereAndLink(FolderOf(linked));
            before = _fx.Ws.DetailedSnapshot(_fx.Ws.Elsewhere, FolderOf("Working"), _fx.Group.ServerRoot);
        });

        var summary = await _fx.DownloadAsync();

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Elsewhere, FolderOf("Working"), _fx.Group.ServerRoot));
        Assert.Equal(NotDownloaded(Reason(FolderOf(linked))), LogLines.Last());
        Assert.Equal(0, _fx.Saves);
        Assert.Empty(_fx.TempFilesLeft());
    }

    /// <summary>Right before the rename: the temporary file is deleted and the copy stays as it was.</summary>
    [Fact]
    public async Task Download_ALinkMadeAfterTheTemporaryFile_IsNotRenamedThrough()
    {
        ChangedOnServer("Current");
        At(OperationPoint.TempWritten, () => _fx.Ws.MoveElsewhereAndLink(FolderOf("Current")), under: FolderOf("Current"));

        var summary = await _fx.DownloadAsync();

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal("obsah " + Name, File.ReadAllText(_fx.CurrentFile(Name)));
        Assert.Equal(NotDownloaded(Reason(FolderOf("Current"))), LogLines.Last());
        Assert.Empty(_fx.TempFilesLeft());
    }

    /// <summary>Current has the version from the server already: an error with the advice, as with any other error there.</summary>
    [Fact]
    public async Task Download_WorkingBecomesALinkAfterCurrentWasReplaced_IsAnError()
    {
        ChangedOnServer("Working");
        List<string> before = [];
        At(OperationPoint.DownloadReplaceWorking, () =>
        {
            _fx.Ws.MoveElsewhereAndLink(FolderOf("Working"));
            before = _fx.Ws.DetailedSnapshot(_fx.Ws.Elsewhere);
        });

        var summary = await _fx.DownloadAsync();

        Assert.Equal((0, 0, 1), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Elsewhere));
        Assert.Equal(
            new[]
            {
                "Error: " + TextFormat.Format(Strings.Log_Download_Failed, DisplayName, Reason(FolderOf("Working"))),
                "Info: " + TextFormat.Format(Strings.Log_Download_CurrentAlreadyNew, DisplayName, "Current"),
            },
            LogLines.TakeLast(2));
    }

    /// <summary>The file on the server is unchanged and the temporary copy of its previous version is deleted.</summary>
    [Fact]
    public async Task Upload_TheBackupOnTheServerBecomesALink_ReplacesNothing()
    {
        ModifiedOnPc(ServerBackup);
        List<string> before = [];
        At(OperationPoint.UploadServerBackupRename, () =>
        {
            _fx.Ws.MoveElsewhereAndLink(_fx.ServerBackupFolder);
            before = _fx.Ws.DetailedSnapshot(_fx.Ws.Elsewhere);
        });

        var summary = await _fx.UploadAsync();

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Elsewhere));
        Assert.Equal("obsah " + Name, File.ReadAllText(_fx.ServerFile(Name)));
        Assert.Equal(NotUploaded(Reason(_fx.ServerBackupFolder)), LogLines.Last());
        Assert.Equal(0, _fx.Saves);
        Assert.Empty(_fx.TempFilesLeft());
    }

    /// <summary>The upload is valid; only Current was not updated, as when its copy is open (3.4).</summary>
    [Fact]
    public async Task Upload_CurrentBecomesALinkAfterTheUpload_IsAWarning()
    {
        ModifiedOnPc("Current");
        List<string> before = [];
        At(OperationPoint.UploadCurrent, () =>
        {
            _fx.Ws.MoveElsewhereAndLink(FolderOf("Current"));
            before = _fx.Ws.DetailedSnapshot(_fx.Ws.Elsewhere);
        });

        var summary = await _fx.UploadAsync();

        Assert.Equal((1, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal("moje úprava", File.ReadAllText(_fx.ServerFile(Name)));
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Elsewhere));
        Assert.Equal("Warning: " + TextFormat.Format(Strings.Log_CurrentNotUpdated, DisplayName, "Current", Reason(FolderOf("Current"))), LogLines.Last());
        Assert.Equal(FileOps.ComputeHash(_fx.ServerFile(Name)), _fx.State.Find(_fx.File(Name).Id)!.BaseHash);
    }

    // ------------------------------------------------------------------ The writers asked directly

    private WorkingWriter Writer(IFreshReader? reader = null, TimeSpan? readTimeout = null) =>
        new(Item, _fx.Log, new WriteSettings(TimeSpan.FromSeconds(5), 3, TimeSpan.FromMilliseconds(20), readTimeout ?? TimeSpan.FromSeconds(5), reader ?? new FileSystemFreshReader(), null, _fx.Log));

    /// <summary>A file with the given last change (local noon of the day) to be saved as a backup.</summary>
    private (string Path, string BackupName, DateTime SavedUtc) Source(int year, string content = "verze")
    {
        var saved = new DateTime(year, 3, 4, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
        var path = Path.Combine(_fx.Ws.Root, $"zdroj {year}.ods");
        TempWorkspace.WriteFile(path, content, saved);
        return (path, BackupName.For(Name, saved), saved);
    }

    private Task WriteToAsync(string folder, WorkingWriter writer)
    {
        var (source, backupName, saved) = Source(DateTime.Now.Year);
        return folder is "Backup" or "Archive"
            ? writer.BackupAsync(source, backupName, saved, Token)
            : writer.ReplaceAsync(source, Path.Combine(FolderOf(folder), Name), saved, FileOps.ComputeHash(source), Token);
    }

    /// <summary>The worst case of the review (docs/rozbor_m4b.md, 2, row 5): the yearly move took foreign files away from where the link leads.</summary>
    [Theory]
    [InlineData("Backup")]
    [InlineData("Archive")]
    public async Task TheYearlyMove_TakesNothingFromWhereALinkLeads(string linked)
    {
        ForeignFileIn("Backup");
        TempWorkspace.WriteFile(Path.Combine(_fx.BackupFolder, "Projekt 2024", "Výkres.pdf"), "cizí výkres", new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        var (source, backupName, saved) = Source(DateTime.Now.Year);
        _fx.Ws.MoveElsewhereAndLink(FolderOf(linked));
        var before = Everything();

        var error = await Assert.ThrowsAsync<LinkedFolderException>(() => Writer().BackupAsync(source, backupName, saved, Token));

        Assert.Equal(Reason(FolderOf(linked)), error.Message);
        Assert.Equal(before, Everything());
    }

    /// <summary>The older backups stay in Backup and the log says so; the backup of this year is saved.</summary>
    [Fact]
    public async Task AYearOfTheArchive_IsNotMovedInto()
    {
        var old = Path.Combine(_fx.BackupFolder, $"Stav sklepu {LastYear}-10-15-10-00.ods");
        TempWorkspace.WriteFile(old, "loňská záloha", new DateTime(LastYear, 10, 15, 8, 0, 0, DateTimeKind.Utc));
        var yearFolder = Path.Combine(_fx.ArchiveFolder, $"{LastYear}");
        _fx.Ws.MoveElsewhereAndLink(yearFolder);
        var (source, backupName, saved) = Source(DateTime.Now.Year);

        var backup = await Writer().BackupAsync(source, backupName, saved, Token);

        Assert.Equal(Path.Combine(_fx.BackupFolder, backupName), backup.Path);
        Assert.Equal("verze", File.ReadAllText(backup.Path));
        Assert.Equal("loňská záloha", File.ReadAllText(old));
        Assert.Empty(Directory.GetFiles(_fx.Ws.Elsewhere, "*", SearchOption.AllDirectories));
        Assert.Equal(new[] { "Warning: " + TextFormat.Format(Strings.Log_NotMovedToArchive, old, Reason(yearFolder)) }, LogLines);
    }

    /// <summary>A backup of last year belongs to that year; not even the same content there counts as saved – it is not in the archive.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABackupOfAYearThatIsALink_IsNotSaved(bool sameContentThere)
    {
        TempWorkspace.WriteFile(Path.Combine(_fx.BackupFolder, $"Stav sklepu {DateTime.Now.Year}-01-01-10-00.ods"), "letošní záloha");
        var (source, backupName, saved) = Source(LastYear);
        var yearFolder = Path.Combine(_fx.ArchiveFolder, $"{LastYear}");
        if (sameContentThere)
            TempWorkspace.WriteFile(Path.Combine(yearFolder, backupName), "verze", saved);
        _fx.Ws.MoveElsewhereAndLink(yearFolder);
        var before = Everything();

        var error = await Assert.ThrowsAsync<LinkedFolderException>(() => Writer().BackupAsync(source, backupName, saved, Token));

        Assert.Equal(Reason(yearFolder), error.Message);
        Assert.Equal(before, Everything());
    }

    /// <summary>The link is there, only its target is gone: the reason is the same and nothing is created where it leads.</summary>
    [Theory]
    [InlineData("Current")]
    [InlineData("Working")]
    [InlineData("Backup")]
    [InlineData("Archive")]
    public async Task ALinkThatLeadsNowhere_IsNotWrittenThrough(string linked)
    {
        var target = _fx.Ws.MoveElsewhereAndLink(FolderOf(linked));
        Directory.Delete(target);

        var error = await Assert.ThrowsAsync<LinkedFolderException>(() => WriteToAsync(linked, Writer()));

        Assert.Equal(Reason(FolderOf(linked)), error.Message);
        Assert.False(Directory.Exists(target));
        Assert.Empty(_fx.Messages);
    }

    [Fact]
    public async Task TheBackupOnTheServer_ThatLeadsNowhere_IsNotCreated()
    {
        var target = _fx.Ws.MoveElsewhereAndLink(_fx.ServerBackupFolder);
        Directory.Delete(target);
        var writer = new ServerWriter(Item, _fx.Log, new WriteSettings(TimeSpan.FromSeconds(5), 3, TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(5), new FileSystemFreshReader(), null, _fx.Log));

        var error = await Assert.ThrowsAsync<LinkedFolderException>(() => writer.EnsureBackupFolderAsync(Token));

        Assert.Equal(Reason(_fx.ServerBackupFolder), error.Message);
        Assert.False(Directory.Exists(target));
    }

    // ------------------------------------------------------------------ It cannot be found out

    /// <summary>It may be a link, so nothing is written – and access denied to a folder is not taken for a file in use and tried again.</summary>
    [Theory]
    [InlineData("Current")]
    [InlineData("Working")]
    [InlineData("Backup")]
    [InlineData("Archive")]
    public async Task Download_AFolderThatCannotBeRead_IsNotWrittenInto(string unreadable)
    {
        ChangedOnServer(unreadable);
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc, _fx.Ws.Server);

        var summary = await _fx.DownloadAsync(_fx.Service(new UnreadableFolder(FolderOf(unreadable))));

        Assert.Equal((0, 0, 1), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc, _fx.Ws.Server));
        Assert.Equal(new[] { "Error: " + TextFormat.Format(Strings.Log_Download_Failed, DisplayName, UnreadableFolder.Reason) }, LogLines);
    }

    [Fact]
    public async Task Upload_ABackupOnTheServerThatCannotBeRead_IsNotWrittenInto()
    {
        ModifiedOnPc(ServerBackup);
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc, _fx.Ws.Server);

        var summary = await _fx.UploadAsync(_fx.Service(new UnreadableFolder(_fx.ServerBackupFolder)));

        Assert.Equal((0, 0, 1), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc, _fx.Ws.Server));
        Assert.Equal(new[] { "Error: " + TextFormat.Format(Strings.Log_Upload_Failed, DisplayName, UnreadableFolder.Reason) }, LogLines);
    }

    /// <summary>A NAS that stopped answering: the look has its limit (CLAUDE.md, rule 6).</summary>
    [Fact]
    public async Task AFolderThatDoesNotAnswer_IsNotWrittenInto()
    {
        using var hanging = new UnreadableFolder(FolderOf("Current"), hangs: true);

        await Assert.ThrowsAsync<TimeoutException>(() => WriteToAsync("Current", Writer(hanging, TimeSpan.FromMilliseconds(200))));

        Assert.False(Directory.Exists(FolderOf("Current")));
    }
}
