// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Links in place of the folders of the managed files in the check and in the windows (docs/rozbor_m4b.md, 3.1 and 3.2):
/// the status stays, the details name the link, and the windows of the download and the upload do not offer a file that
/// would be written through it. The links are there before the check; they are real junctions, in the workspace only
/// (CLAUDE.md, rule 8).
/// </summary>
public sealed class FileLinkWindowTests : IDisposable
{
    private const string Name = "Stav sklepu.ods";
    private const string Other = "Ceník.ods";
    private const string New = "Nový soupis.ods";

    /// <summary>The folder Backup on the server; the other names are folders on the PC.</summary>
    private const string ServerBackup = "Backup on the server";

    private readonly OperationFixture _fx = new(Name, Other, New);

    public void Dispose() => _fx.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DateTime Recently => DateTime.UtcNow.AddMinutes(-5);

    private static int LastYear => DateTime.Now.Year - 1;

    /// <summary>In the middle of the last year, so the year is the same in every time zone.</summary>
    private static DateTime InLastYear => new(LastYear, 6, 15, 10, 0, 0, DateTimeKind.Utc);

    private string FolderOf(string place) => place == ServerBackup ? _fx.ServerBackupFolder : Path.Combine(_fx.Group.PcRoot, place);

    private static string IsLink(string folder) => TextFormat.Format(Strings.Check_FolderIsLink, folder);

    private void UseMode(bool temporaryMode)
    {
        if (temporaryMode)
            _fx.UseTemporaryMode();
    }

    private void ChangedOnServer(string name, DateTime? saved = null)
    {
        _fx.Downloaded(name);
        TempWorkspace.WriteFile(_fx.ServerFile(name), "kolega doplnil " + name, saved ?? Recently);
    }

    private void ModifiedOnPc(string name, DateTime? saved = null)
    {
        _fx.Downloaded(name);
        TempWorkspace.WriteFile(_fx.WorkingFile(name), "moje úprava " + name, saved ?? Recently);
    }

    /// <summary>The file only on the PC, not on the server.</summary>
    private void OnlyOnPc(string name, DateTime? saved = null)
    {
        File.Delete(_fx.ServerFile(name));
        TempWorkspace.WriteFile(_fx.WorkingFile(name), "nový soupis", saved ?? Recently);
    }

    private async Task<FileCheckResult> CheckAsync(ServerSyncService? service = null) =>
        (await (service ?? _fx.Service()).CheckAsync(_fx.Items, _fx.State, cancellationToken: Token)).Results[0];

    private async Task<DownloadPlanItem> InDownloadAsync(string name) =>
        (await _fx.Service().PlanDownloadAsync(_fx.Items, _fx.State, cancellationToken: Token)).Items.Single(item => item.Item.FileName == name);

    /// <summary>The file in the window of the upload, or null when the window does not show it.</summary>
    private async Task<UploadCandidate?> InUploadAsync(string name) =>
        (await _fx.Service().PrepareUploadAsync(_fx.Items, _fx.State, cancellationToken: Token)).Items.SingleOrDefault(item => item.Item.FileName == name);

    // ------------------------------------------------------------------ The check (3.1)

    [Theory]
    [InlineData(ServerBackup, FolderKind.ServerBackup, false)]
    [InlineData("Current", FolderKind.Current, false)]
    [InlineData("Working", FolderKind.Working, false)]
    [InlineData("Backup", FolderKind.Backup, false)]
    [InlineData("Archive", FolderKind.Archive, false)]
    [InlineData(ServerBackup, FolderKind.ServerBackup, true)]
    [InlineData("Current", FolderKind.Current, true)]
    [InlineData("Working", FolderKind.Working, true)]
    [InlineData("Backup", FolderKind.Backup, true)]
    [InlineData("Archive", FolderKind.Archive, true)]
    public async Task CheckServer_KeepsTheStatusAndNamesTheLink(string linked, FolderKind kind, bool temporaryMode)
    {
        UseMode(temporaryMode);
        ModifiedOnPc(Name);
        _fx.Ws.MoveElsewhereAndLink(FolderOf(linked));

        var round = await _fx.Service().CheckAsync(_fx.Items, _fx.State, cancellationToken: Token);

        var result = round.Results[0];
        Assert.Equal(FileState.ModifiedOnPc, result.State);
        Assert.Equal((Strings.Check_ModifiedOnPc, IsLink(FolderOf(linked))), (result.Detail, result.LinkDetail));
        Assert.Equal([new LinkedFolder(kind, FolderOf(linked))], result.LinkedFolders);
        Assert.Equal([new FolderLink("UKÁZKA 1", FolderOf(linked))], round.FolderLinks);
    }

    [Fact]
    public async Task CheckServer_WithoutALink_SaysNothing()
    {
        _fx.Downloaded(Name);
        Directory.CreateDirectory(_fx.ServerBackupFolder);
        Directory.CreateDirectory(_fx.BackupFolder);

        var round = await _fx.Service().CheckAsync(_fx.Items, _fx.State, cancellationToken: Token);

        Assert.Equal((Strings.Check_Ok, string.Empty), (round.Results[0].Detail, round.Results[0].LinkDetail));
        Assert.Empty(round.Results[0].LinkedFolders);
        Assert.Empty(round.FolderLinks);
    }

    /// <summary>The check after the start does not touch the server, so it does not ask about the Backup there.</summary>
    [Fact]
    public async Task CheckAfterTheStart_LooksOnlyAtTheWorkingFolders()
    {
        _fx.Downloaded(Name);
        foreach (var folder in new[] { ServerBackup, "Current", "Working", "Backup", "Archive" })
            _fx.Ws.MoveElsewhereAndLink(FolderOf(folder));
        using var reader = new HangingCheckReader();

        var round = await CheckFixture.CreateService(reader).CheckLocalAsync(_fx.Items, _fx.State, cancellationToken: Token);

        Assert.Equal(new[] { "Current", "Working", "Backup", "Archive" }.Select(FolderOf), round.Results[0].LinkedFolders.Select(link => link.Path));
        Assert.Equal(new[] { "Current", "Working", "Backup", "Archive" }.Select(FolderOf), round.FolderLinks.Select(link => link.Path));
        Assert.DoesNotContain(reader.LinkLooks, path => path.StartsWith(_fx.Ws.Server, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task EachFolderOfAGroup_IsLookedAtOnceForAllItsFiles()
    {
        _fx.Downloaded(Name);
        _fx.Downloaded(Other);
        using var reader = new HangingCheckReader();

        await CheckFixture.CreateService(reader).CheckAsync(_fx.Items, _fx.State, cancellationToken: Token);

        Assert.Equal(
            new[] { ServerBackup, "Current", "Working", "Backup", "Archive" }.Select(FolderOf).Order(StringComparer.Ordinal),
            reader.LinkLooks.Order(StringComparer.Ordinal));
    }

    /// <summary>Only Working is needed for the comparison; what was in a link that leads nowhere is not known.</summary>
    [Theory]
    [InlineData("Working", FileState.Error)]
    [InlineData("Current", FileState.Ok)]
    [InlineData("Backup", FileState.Ok)]
    [InlineData("Archive", FileState.Ok)]
    [InlineData(ServerBackup, FileState.Ok)]
    public async Task ALinkThatLeadsNowhere_IsTheReasonAndNotAMessageOfWindows(string linked, FileState state)
    {
        _fx.Downloaded(Name);
        _fx.Ws.LinkToNowhere(FolderOf(linked));

        var result = await CheckAsync();

        Assert.Equal(state, result.State);
        Assert.Equal((state == FileState.Ok ? Strings.Check_Ok : string.Empty, IsLink(FolderOf(linked))), (result.Detail, result.LinkDetail));
        Assert.Null(result.ErrorMessage);
    }

    /// <summary>The check only reads: whether something may be written there the writer finds out right before the write.</summary>
    [Fact]
    public async Task AFolderThatCannotBeLookedAt_IsNotTakenForALink()
    {
        ModifiedOnPc(Name);
        using var reader = new HangingCheckReader();
        reader.Fail(_fx.BackupFolder, new UnauthorizedAccessException("Přístup odepřen."));

        var result = await CheckAsync(CheckFixture.CreateService(reader));

        Assert.Equal(FileState.ModifiedOnPc, result.State);
        Assert.Equal(Strings.Check_ModifiedOnPc, result.Detail);
        Assert.Empty(result.LinkedFolders);
    }

    [Theory]
    [InlineData("Archive", FileState.WorkingFoldersUnavailable)]
    [InlineData(ServerBackup, FileState.ServerUnavailable)]
    public async Task AFolderThatDoesNotAnswer_MakesItsPlaceUnavailable(string hanging, FileState state)
    {
        _fx.Downloaded(Name);
        using var reader = new HangingCheckReader();
        reader.HangUnder(FolderOf(hanging));

        var result = await CheckAsync(CheckFixture.CreateService(reader, readTimeout: TimeSpan.FromMilliseconds(300)));

        Assert.Equal(state, result.State);
        Assert.Empty(result.LinkedFolders);
    }

    // ------------------------------------------------------------------ The window of the download (3.2)

    /// <summary>Also a file without a conflict: every download saves the version from the server to Backup.</summary>
    [Theory]
    [InlineData("Current", false)]
    [InlineData("Working", false)]
    [InlineData("Backup", false)]
    [InlineData("Archive", false)]
    [InlineData("Current", true)]
    [InlineData("Working", true)]
    [InlineData("Backup", true)]
    [InlineData("Archive", true)]
    public async Task Download_OffersNoFileOfTheGroup(string linked, bool temporaryMode)
    {
        UseMode(temporaryMode);
        ChangedOnServer(Name);
        ModifiedOnPc(Other);
        TempWorkspace.WriteFile(_fx.ServerFile(Other), "konflikt", Recently);
        _fx.Ws.MoveElsewhereAndLink(FolderOf(linked));

        var plan = await _fx.Service().PlanDownloadAsync(_fx.Items, _fx.State, cancellationToken: Token);

        Assert.All(plan.Items, item => Assert.Equal((false, false, IsLink(FolderOf(linked))), (item.CanDownload, item.SelectedByDefault, item.Blocked)));
    }

    [Fact]
    public async Task Download_WithALinkInPlaceOfBackupOnTheServer_IsOffered()
    {
        ChangedOnServer(Name);
        _fx.Ws.MoveElsewhereAndLink(_fx.ServerBackupFolder);

        var item = await InDownloadAsync(Name);

        Assert.True(item.CanDownload);
        Assert.True(item.SelectedByDefault);
    }

    [Fact]
    public async Task Download_NamesEveryLink()
    {
        ChangedOnServer(Name);
        _fx.Ws.MoveElsewhereAndLink(_fx.ArchiveFolder);
        _fx.Ws.MoveElsewhereAndLink(_fx.BackupFolder);

        Assert.Equal(IsLink(_fx.BackupFolder) + " " + IsLink(_fx.ArchiveFolder), (await InDownloadAsync(Name)).Blocked);
    }

    /// <summary>The status is the whole reason: a link is not, above all not in place of the Backup on the server, where a download writes nothing.</summary>
    [Theory]
    [InlineData(ServerBackup)]
    [InlineData("Backup")]
    public async Task Download_OfAFileThatIsNotOnTheServer_SaysOnlyThat(string linked)
    {
        OnlyOnPc(New);
        _fx.Ws.MoveElsewhereAndLink(FolderOf(linked));

        Assert.Equal(Strings.Check_NewOnPc, (await InDownloadAsync(New)).Blocked);
    }

    /// <summary>The status Error has no sentence of its own then: each window names the links the operation would write through and Working.</summary>
    [Fact]
    public async Task BothWindows_WithWorkingThatLeadsNowhere_NameTheLinks()
    {
        _fx.Downloaded(Name);
        _fx.Ws.LinkToNowhere(FolderOf("Working"));
        foreach (var folder in new[] { ServerBackup, "Current", "Backup", "Archive" })
            _fx.Ws.MoveElsewhereAndLink(FolderOf(folder));

        Assert.Equal(Links("Current", "Working", "Backup", "Archive"), (await InDownloadAsync(Name)).Blocked);
        Assert.Equal(Links(ServerBackup, "Current", "Working", "Backup", "Archive"), (await InUploadAsync(Name))?.Blocked);

        string Links(params string[] folders) => string.Join(" ", folders.Select(folder => IsLink(FolderOf(folder))));
    }

    // ------------------------------------------------------------------ The window of the upload (3.2)

    [Fact]
    public async Task Upload_OfAFileMissingOnTheServer_SaysOnlyThat()
    {
        ModifiedOnPc(Name);
        File.Delete(_fx.ServerFile(Name));
        _fx.Ws.MoveElsewhereAndLink(FolderOf("Working"));

        var candidate = await InUploadAsync(Name);

        Assert.NotNull(candidate);
        Assert.StartsWith(Strings.Check_ServerFileMissing, candidate.Blocked, StringComparison.Ordinal);
        Assert.DoesNotContain(FolderOf("Working"), candidate.Blocked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ServerBackup, false)]
    [InlineData("Current", false)]
    [InlineData("Backup", false)]
    [InlineData("Archive", false)]
    [InlineData(ServerBackup, true)]
    [InlineData("Current", true)]
    [InlineData("Backup", true)]
    [InlineData("Archive", true)]
    public async Task Upload_ShowsTheReasonAndNoWrite(string linked, bool temporaryMode)
    {
        UseMode(temporaryMode);
        ModifiedOnPc(Name);
        _fx.Ws.MoveElsewhereAndLink(FolderOf(linked));

        var candidate = await InUploadAsync(Name);

        Assert.NotNull(candidate);
        Assert.False(candidate.CanUpload);
        Assert.Equal(IsLink(FolderOf(linked)), candidate.Blocked);
        Assert.Empty(candidate.Lines);
        Assert.Null(candidate.ServerBackupPath);
    }

    /// <summary>From Working the upload only reads.</summary>
    [Fact]
    public async Task Upload_WithALinkInPlaceOfWorking_IsOffered()
    {
        ModifiedOnPc(Name);
        _fx.Ws.MoveElsewhereAndLink(FolderOf("Working"));

        var candidate = await InUploadAsync(Name);

        Assert.NotNull(candidate);
        Assert.True(candidate.CanUpload);
        Assert.Equal(2, candidate.Lines.Count);
    }

    /// <summary>A file that is not on the server yet has no previous version to save there.</summary>
    [Theory]
    [InlineData(ServerBackup, true)]
    [InlineData("Working", true)]
    [InlineData("Current", false)]
    [InlineData("Backup", false)]
    [InlineData("Archive", false)]
    public async Task Upload_OfANewFile_NeedsOnlyTheFoldersOnThePc(string linked, bool offered)
    {
        OnlyOnPc(New);
        _fx.Ws.MoveElsewhereAndLink(FolderOf(linked));

        var candidate = await InUploadAsync(New);

        Assert.NotNull(candidate);
        Assert.Equal((offered, offered), (candidate.CanUpload, candidate.IsNewOnServer));
        Assert.Equal(offered ? null : IsLink(FolderOf(linked)), candidate.Blocked);
    }

    /// <summary>A link alone does not open the window: an unmodified file and a copy with the same content have nothing to upload.</summary>
    [Fact]
    public async Task Upload_DoesNotShowAFileWithoutChanges()
    {
        _fx.Downloaded(Name);
        _fx.Downloaded(Other);
        _fx.State.Files.Remove(_fx.File(Other).Id);
        foreach (var folder in new[] { ServerBackup, "Current", "Working", "Backup", "Archive" })
            _fx.Ws.MoveElsewhereAndLink(FolderOf(folder));

        var plan = await _fx.Service().PrepareUploadAsync(_fx.Items, _fx.State, cancellationToken: Token);

        Assert.True(plan.IsEmpty);
    }

    // ------------------------------------------------------------------ A year in Archive (3.2)

    /// <summary>A backup from this year in Backup: backups from the last year belong to Archive\yyyy, which is a link.</summary>
    private string LastYearIsALink(bool backupFromThisYear = true)
    {
        if (backupFromThisYear)
            TempWorkspace.WriteFile(Path.Combine(_fx.BackupFolder, $"Jiný {DateTime.Now.Year}-01-01-10-00.ods"), "letošní");
        var folder = Path.Combine(_fx.ArchiveFolder, LastYear.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _fx.Ws.MoveElsewhereAndLink(folder);
        return folder;
    }

    [Fact]
    public async Task Check_DoesNotLookAtTheYears()
    {
        _fx.Downloaded(Name);
        LastYearIsALink();

        var result = await CheckAsync();

        Assert.Equal(Strings.Check_Ok, result.Detail);
        Assert.Empty(result.LinkedFolders);
    }

    [Fact]
    public async Task Download_OfAVersionThatBelongsToALinkedYear_IsNotOffered()
    {
        ChangedOnServer(Name, saved: InLastYear);
        ChangedOnServer(Other);
        var year = LastYearIsALink();

        Assert.Equal(IsLink(year), (await InDownloadAsync(Name)).Blocked);
        Assert.True((await InDownloadAsync(Other)).CanDownload);
    }

    /// <summary>The version from the server is from this year, but the copy that would be overwritten is not.</summary>
    [Fact]
    public async Task Download_OverACopyThatBelongsToALinkedYear_IsNotOffered()
    {
        ModifiedOnPc(Name, saved: InLastYear);
        TempWorkspace.WriteFile(_fx.ServerFile(Name), "kolega doplnil", Recently);
        ChangedOnServer(Other);
        TempWorkspace.WriteFile(_fx.CurrentFile(Other), "někdo upravil Aktuální", InLastYear);
        var year = LastYearIsALink();

        Assert.Equal(IsLink(year), (await InDownloadAsync(Name)).Blocked);
        Assert.Equal(IsLink(year), (await InDownloadAsync(Other)).Blocked);
    }

    [Fact]
    public async Task Upload_OfACopyThatBelongsToALinkedYear_IsNotOffered()
    {
        ModifiedOnPc(Name, saved: InLastYear);
        ModifiedOnPc(Other);
        OnlyOnPc(New, saved: InLastYear);
        var year = LastYearIsALink();

        Assert.Equal(IsLink(year), (await InUploadAsync(Name))!.Blocked);
        Assert.True((await InUploadAsync(Other))!.CanUpload);
        Assert.Equal(IsLink(year), (await InUploadAsync(New))!.Blocked);
    }

    /// <summary>Without a newer backup they stay in Backup, so the link does not matter – and the operation then really does them.</summary>
    [Fact]
    public async Task BackupsOfTheNewestYear_StayInBackup()
    {
        ChangedOnServer(Name, saved: InLastYear);
        ModifiedOnPc(Other, saved: InLastYear);
        LastYearIsALink(backupFromThisYear: false);
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Elsewhere);

        Assert.True((await InDownloadAsync(Name)).CanDownload);
        Assert.True((await InUploadAsync(Other))!.CanUpload);
        Assert.Equal(1, (await _fx.UploadAsync(null, Other)).Done);
        Assert.Equal(1, (await _fx.DownloadAsync(null, Name)).Done);

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Elsewhere));
    }

    /// <summary>The backup of the first file is from this year; the one of the second then belongs to the linked year.</summary>
    [Fact]
    public async Task AFileBeforeInTheWindow_BringsTheNewestYear()
    {
        ModifiedOnPc(Name);
        ModifiedOnPc(Other, saved: InLastYear);
        var year = LastYearIsALink(backupFromThisYear: false);

        Assert.True((await InUploadAsync(Name))!.CanUpload);
        Assert.Equal(IsLink(year), (await InUploadAsync(Other))!.Blocked);

        var summary = await _fx.UploadAsync();
        Assert.Equal((1, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
    }

    // ------------------------------------------------------------------ Nothing is written

    [Fact]
    public async Task TheCheckAndBothPreparations_WriteNothing()
    {
        ChangedOnServer(Name);
        ModifiedOnPc(Other);
        OnlyOnPc(New);
        LastYearIsALink();
        foreach (var folder in new[] { ServerBackup, "Current", "Working", "Backup" })
            _fx.Ws.MoveElsewhereAndLink(FolderOf(folder));
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Root);

        await CheckAsync();
        await InDownloadAsync(Name);
        await InUploadAsync(Other);

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Root));
    }
}
