// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.Json;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Download of the managed folders (docs/rozbor_m3b.md, 6 and 18): what the preparation offers, the copies with the time
/// of the server and the baselines, no backups, nothing deleted, a deleted file only when checked, an error in each step,
/// a copy changed or a file appeared meanwhile, and that the server is only read. All in a TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class FolderDownloadTests : IDisposable
{
    private const string Folder = "Originals";
    private const string Failure = "The network name is no longer available.";

    private readonly FolderFixture _fx = new(Folder);

    public void Dispose() => _fx.Dispose();

    private static DateTime Recently => DateTime.UtcNow.AddMinutes(-5);

    private static FolderDownloadFile File(FolderDownloadItem plan, string relativePath) =>
        plan.Files.Single(file => file.RelativePath == relativePath);

    private string Baseline(string relativePath) =>
        JsonSerializer.Serialize(_fx.State.FindFolder(_fx.Folder.Id)?.Find(relativePath));

    private static string NotDownloaded(string relativePath, string reason) =>
        TextFormat.Format(Strings.Log_FolderNotDownloaded, Folder, relativePath, reason);

    // ------------------------------------------------------------------ A forged server (docs/bezpecnost.md, finding 6)

    /// <summary>
    /// The server lists a file of the managed folder under a name that leads into Working: it is not offered, not
    /// downloaded and counted as skipped; the other files are downloaded.
    /// </summary>
    [Fact]
    public async Task FileWhoseNameLeadsElsewhere_IsLeftOut()
    {
        const string Forged = @"..\Working\Podvržený.ods";
        TempWorkspace.WriteFile(_fx.ServerFile(Forged), "podvržený");
        _fx.OnServer("Román A1.jpg", "foto");
        var service = _fx.OperationService(new ForgedCheckReader(_fx.ServerFolder, new FolderEntry(Forged, 11, DateTime.UtcNow, FileAttributes.Archive)));

        var plan = await _fx.PlanDownloadAsync(service);
        var summary = await _fx.DownloadAsync(service);

        Assert.Equal(["Román A1.jpg"], plan.Files.Select(file => file.RelativePath));
        Assert.Equal((1, Path.Combine(_fx.ServerFolder, Forged)), (plan.Check.Skipped, Assert.Single(plan.Check.InvalidNames)));
        Assert.Equal((1, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal([_fx.PcFile("Román A1.jpg")], Directory.GetFiles(_fx.Group.PcRoot, "*", SearchOption.AllDirectories));
    }

    // ------------------------------------------------------------------ The preparation (6.1 and 6.2)

    [Fact]
    public async Task Plan_NewAndChangedAreChecked_DeletedOnThePcIsNot_TheRestIsNotOffered()
    {
        _fx.Synced("změněný.jpg", "původní");
        _fx.OnServer("změněný.jpg", "kolega upravil", Recently);
        _fx.OnServer(@"Sklep 2027\Román\nový.jpg", "nový");
        _fx.Synced("smazaný na PC.jpg", "foto");
        System.IO.File.Delete(_fx.PcFile("smazaný na PC.jpg"));
        _fx.Synced("beze změny.jpg", "stejný");
        _fx.Synced("smazaný na serveru.jpg", "foto");
        System.IO.File.Delete(_fx.ServerFile("smazaný na serveru.jpg"));
        _fx.OnPc("jen na PC.jpg", "můj");

        var plan = await _fx.PlanDownloadAsync();

        Assert.True(plan.CanDownload);
        Assert.Equal(3, plan.Files.Count);
        Assert.Equal(FolderDownloadAction.Changed, File(plan, "změněný.jpg").Action);
        Assert.True(File(plan, "změněný.jpg").SelectedByDefault);
        var added = File(plan, @"Sklep 2027\Román\nový.jpg");
        Assert.Equal(FolderDownloadAction.New, added.Action);
        Assert.True(added.SelectedByDefault);
        Assert.Equal(new[] { "Sklep 2027", @"Sklep 2027\Román" }, added.NewFolders);
        var deleted = File(plan, "smazaný na PC.jpg");
        Assert.Equal(FolderDownloadAction.Return, deleted.Action);
        Assert.False(deleted.SelectedByDefault);
        Assert.Equal(1, plan.DeletedOnServer);
    }

    [Fact]
    public async Task Plan_SameFilesWithoutBaseline_OnlyGetTheBaseline()
    {
        _fx.OnServer("převzatý.jpg", "stejný obsah");
        _fx.OnPc("převzatý.jpg", "stejný obsah");

        var plan = await _fx.PlanDownloadAsync();

        var file = Assert.Single(plan.Files);
        Assert.Equal(FolderDownloadAction.Baseline, file.Action);
        Assert.False(file.SelectedByDefault);
        Assert.True(plan.HasWork);
    }

    [Fact]
    public async Task Plan_NotComparedWithTheSameContent_OnlyGetsTheBaseline()
    {
        _fx.OnServer("foto.jpg", "stejný obsah", FolderFixture.Earlier);
        _fx.OnPc("foto.jpg", "stejný obsah", FolderFixture.Earlier.AddHours(1));

        var plan = await _fx.PlanDownloadAsync();

        var file = Assert.Single(plan.Files);
        Assert.Equal(FolderDownloadAction.Baseline, file.Action);
        Assert.Equal(FileOps.ComputeHash(_fx.ServerFile("foto.jpg")), file.Hash);
    }

    [Fact]
    public async Task Plan_NotComparedWithAnotherContent_IsAConflict()
    {
        _fx.OnServer("foto.jpg", "obsah serveru", FolderFixture.Earlier);
        _fx.OnPc("foto.jpg", "obsah na PC!", FolderFixture.Earlier.AddHours(1));

        var plan = await _fx.PlanDownloadAsync();

        var file = Assert.Single(plan.Files);
        Assert.Equal(FolderDownloadAction.Blocked, file.Action);
        Assert.True(file.IsConflict);
        Assert.Equal(Strings.FolderFile_ConflictNoBaseline, file.Blocked);
    }

    [Fact]
    public async Task Plan_ChangedOnBothSides_IsBlocked()
    {
        _fx.Synced("foto.jpg", "původní");
        _fx.OnServer("foto.jpg", "kolega", Recently);
        _fx.OnPc("foto.jpg", "já, delší", Recently);

        var plan = await _fx.PlanDownloadAsync();

        var file = Assert.Single(plan.Files);
        Assert.Equal(FolderDownloadAction.Blocked, file.Action);
        Assert.True(file.IsConflict);
        Assert.False(string.IsNullOrEmpty(file.Blocked));
    }

    [Fact]
    public async Task Plan_OpenOnThePc_IsBlocked_OpenOnTheServer_HasANote()
    {
        _fx.Synced("na PC.ods", "původní");
        _fx.OnServer("na PC.ods", "kolega", Recently);
        TempWorkspace.CreateLibreOfficeLock(_fx.PcFile("na PC.ods"), "Kája Dvořáček", "PC-KANCELAR");
        _fx.Synced("na serveru.ods", "původní");
        _fx.OnServer("na serveru.ods", "kolega", Recently);
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile("na serveru.ods"), "Jana Dvořáková", "PC-SKLEP");

        var plan = await _fx.PlanDownloadAsync();

        var onPc = File(plan, "na PC.ods");
        Assert.Equal(FolderDownloadAction.Blocked, onPc.Action);
        Assert.Contains("Kája Dvořáček", onPc.Blocked, StringComparison.Ordinal);
        Assert.False(onPc.IsConflict);
        var onServer = File(plan, "na serveru.ods");
        Assert.Equal(FolderDownloadAction.Changed, onServer.Action);
        Assert.Contains("Jana Dvořáková", onServer.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_FolderMissingOnTheServer_CannotBeDownloaded()
    {
        Directory.Delete(_fx.ServerFolder);

        var plan = await _fx.PlanDownloadAsync();

        Assert.False(plan.CanDownload);
        Assert.Equal(plan.Check.Detail, plan.Blocked);
        Assert.Empty(plan.Files);
    }

    [Fact]
    public async Task Plan_NewFolderOnThePc_IsOnlyReadNotCreated()
    {
        _fx.OnServer(@"Sklep 2027\nový.jpg", "nový");
        var before = _fx.Ws.Snapshot();

        var plan = await _fx.PlanDownloadAsync();

        Assert.True(plan.PcFolderMissing);
        Assert.Equal(before, _fx.Ws.Snapshot());
    }

    [Theory]
    [InlineData("foto.jpg", "", "")]
    [InlineData(@"A\foto.jpg", "", "A")]
    [InlineData(@"A\B\C\foto.jpg", "A", @"A\B|A\B\C")]
    [InlineData(@"A\B\foto.jpg", @"A|A\B", "")]
    public void MissingFolders_FromTheTop(string relativePath, string existing, string expected)
    {
        var folders = FolderCheckResult.FolderSet(existing.Split('|', StringSplitOptions.RemoveEmptyEntries));

        var missing = ServerSyncService.MissingFolders(relativePath, folders);

        Assert.Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries), missing);
    }

    // ------------------------------------------------------------------ The download (6.3)

    [Fact]
    public async Task Download_NewFile_WithTheTimeOfTheServer_InNewSubfolders_AndRecordsTheBaseline()
    {
        _fx.Synced("starý.jpg", "foto");
        var saved = new DateTime(2026, 12, 9, 7, 45, 0, DateTimeKind.Utc);
        var server = _fx.OnServer(@"Sklep 2027\Román\nový.jpg", "nová fotka", saved);

        var summary = await _fx.DownloadAsync();

        var copy = _fx.PcFile(@"Sklep 2027\Román\nový.jpg");
        Assert.Equal(1, summary.Done);
        Assert.Equal("nová fotka", System.IO.File.ReadAllText(copy));
        Assert.Equal(saved, System.IO.File.GetLastWriteTimeUtc(copy));
        var baseline = _fx.State.FindFolder(_fx.Folder.Id)!.Find(@"Sklep 2027\Román\nový.jpg")!;
        Assert.True(baseline.IsComplete);
        Assert.Equal(saved, baseline.ServerLastWriteUtc);
        Assert.Equal(new FileInfo(server).Length, baseline.ServerLength);
        Assert.Equal(saved, baseline.PcLastWriteUtc);
        Assert.Equal(new FileInfo(copy).Length, baseline.PcLength);
        Assert.Equal(FileOps.ComputeHash(server), baseline.Hash);
        Assert.NotNull(_fx.State.FindFolder(_fx.Folder.Id)!.LastDownloadUtc);
        Assert.Equal(1, _fx.Saves);
        Assert.Contains(TextFormat.Format(Strings.Log_FolderCreatedOnPc, Folder, @"Sklep 2027, Sklep 2027\Román"), _fx.Messages);
        Assert.Contains(TextFormat.Format(Strings.Log_FolderDownloaded, Folder, TextFormat.Format(Strings.Log_Part_New, 1), _fx.PcFolder), _fx.Messages);
        Assert.DoesNotContain(TextFormat.Format(Strings.Log_FolderFileDownloaded, Folder, @"Sklep 2027\Román\nový.jpg", copy), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());

        var check = await _fx.CheckAsync();
        Assert.Equal(ManagedFolderState.Unchanged, check.State);
    }

    [Fact]
    public async Task Download_MissingManagedFolder_IsCreatedAndLoggedWithItsFullPath()
    {
        _fx.OnServer("foto.jpg", "foto");

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal("foto", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderCreated, _fx.Group.PcRoot), _fx.Messages);
        Assert.Contains(TextFormat.Format(Strings.Log_FolderCreated, _fx.PcFolder), _fx.Messages);
    }

    [Fact]
    public async Task Download_ChangedFile_OverwritesTheCopyWithoutABackup()
    {
        _fx.Synced("foto.jpg", "původní");
        _fx.OnServer("foto.jpg", "kolega upravil", Recently);

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal("kolega upravil", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
        var onPc = Directory.GetFileSystemEntries(_fx.Group.PcRoot, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(_fx.Group.PcRoot, path))
            .Order(StringComparer.Ordinal);
        Assert.Equal(new[] { Folder, Path.Combine(Folder, "foto.jpg") }, onPc);
        Assert.Contains(TextFormat.Format(Strings.Log_FolderDownloaded, Folder, TextFormat.Format(Strings.Log_Part_Changed, 1), _fx.PcFolder), _fx.Messages);
        Assert.Equal(FileOps.ComputeHash(_fx.ServerFile("foto.jpg")), _fx.State.FindFolder(_fx.Folder.Id)!.Find("foto.jpg")!.Hash);
    }

    [Fact]
    public async Task Download_CopySavedAgainWithTheSameContent_IsOverwritten()
    {
        _fx.Synced("foto.jpg", "původní");
        System.IO.File.SetLastWriteTimeUtc(_fx.PcFile("foto.jpg"), Recently);
        _fx.OnServer("foto.jpg", "kolega upravil", Recently);

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal("kolega upravil", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
    }

    [Fact]
    public async Task Download_DeletedOnThePc_ComesBackOnlyWhenChecked()
    {
        _fx.Synced("foto.jpg", "foto");
        System.IO.File.Delete(_fx.PcFile("foto.jpg"));
        _fx.OnServer("nový.jpg", "nový");

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Done);
        Assert.False(System.IO.File.Exists(_fx.PcFile("foto.jpg")));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderDeletedOnPc, Folder, 1), _fx.Messages);

        _fx.Entries.Clear();
        summary = await _fx.DownloadAsync(choose: file => file.Action == FolderDownloadAction.Return);

        Assert.Equal(1, summary.Done);
        Assert.Equal("foto", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderDownloaded, Folder, TextFormat.Format(Strings.Log_Part_Returned, 1), _fx.PcFolder), _fx.Messages);
        Assert.DoesNotContain(TextFormat.Format(Strings.Log_FolderDeletedOnPc, Folder, 1), _fx.Messages);
    }

    [Fact]
    public async Task Download_DeletedOnTheServer_StaysOnThePc()
    {
        _fx.Synced("foto.jpg", "foto");
        System.IO.File.Delete(_fx.ServerFile("foto.jpg"));
        _fx.OnServer("nový.jpg", "nový");
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc);

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc).Where(line => !line.Contains("nový.jpg", StringComparison.Ordinal)));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderDeletedOnServer, Folder, 1), _fx.Messages);
        Assert.NotNull(_fx.State.FindFolder(_fx.Folder.Id)!.Find("foto.jpg"));
    }

    /// <summary>A folder with nothing to download does not take part: its deleted files stay only in its status (9.2).</summary>
    [Fact]
    public async Task Download_FolderWithOnlyDeletedFiles_DoesNotTakePart()
    {
        _fx.Synced("foto.jpg", "foto");
        System.IO.File.Delete(_fx.ServerFile("foto.jpg"));
        var plan = await _fx.PlanDownloadAsync();

        Assert.False(plan.HasWork);
        Assert.Equal(1, plan.DeletedOnServer);
    }

    [Fact]
    public async Task Download_FileMissingOnBothSides_LosesItsBaseline()
    {
        _fx.Synced("foto.jpg", "foto");
        System.IO.File.Delete(_fx.ServerFile("foto.jpg"));
        System.IO.File.Delete(_fx.PcFile("foto.jpg"));
        _fx.OnServer("nový.jpg", "nový");

        await _fx.DownloadAsync();

        Assert.Null(_fx.State.FindFolder(_fx.Folder.Id)!.Find("foto.jpg"));
    }

    [Fact]
    public async Task Download_SameFilesWithoutBaseline_GetTheirBaselines_WithoutCopying()
    {
        _fx.OnServer("a.jpg", "stejné a");
        _fx.OnPc("a.jpg", "stejné a");
        _fx.OnServer(@"Román\b.jpg", "stejné b", FolderFixture.Earlier);
        _fx.OnPc(@"Román\b.jpg", "stejné b", FolderFixture.Earlier.AddHours(1));
        _fx.OnServer("nový.jpg", "nový");
        var copies = _fx.Ws.DetailedSnapshot(_fx.PcFolder);

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal(copies, _fx.Ws.DetailedSnapshot(_fx.PcFolder).Where(line => !line.Contains("nový.jpg", StringComparison.Ordinal)));
        var state = _fx.State.FindFolder(_fx.Folder.Id)!;
        Assert.Equal(FileOps.ComputeHash(_fx.PcFile("a.jpg")), state.Find("a.jpg")!.Hash);
        Assert.Equal(FileOps.ComputeHash(_fx.PcFile(@"Román\b.jpg")), state.Find(@"Román\b.jpg")!.Hash);
        Assert.Contains(TextFormat.Format(Strings.Log_FolderBaselines, Folder, 2), _fx.Messages);

        var check = await _fx.CheckAsync();
        Assert.Equal(ManagedFolderState.Unchanged, check.State);
        Assert.All(check.Files, file => Assert.False(file.NeedsBaseline));
    }

    [Fact]
    public async Task Download_OnlyBaselines_AreNotCountedAsDownloaded()
    {
        _fx.OnServer("a.jpg", "stejné");
        _fx.OnPc("a.jpg", "stejné");

        var summary = await _fx.DownloadAsync();

        Assert.Equal(0, summary.Done);
        Assert.NotNull(_fx.State.FindFolder(_fx.Folder.Id)!.Find("a.jpg"));
        Assert.Equal(1, _fx.Saves);
    }

    [Fact]
    public async Task Download_BaselineOfACopyChangedAfterTheWindow_IsNotSaved()
    {
        _fx.OnServer("a.jpg", "stejné");
        _fx.OnPc("a.jpg", "stejné");
        var service = _fx.OperationService();
        var plan = await _fx.PlanDownloadAsync(service);
        _fx.OnPc("a.jpg", "upraveno", Recently);

        var summary = await _fx.ExecuteDownloadAsync(service, [plan]);

        Assert.Equal(1, summary.Skipped);
        Assert.Null(_fx.State.FindFolder(_fx.Folder.Id)?.Find("a.jpg"));
        Assert.Contains(NotDownloaded("a.jpg", Strings.Reason_PcCopyChanged), _fx.Messages);
    }

    [Fact]
    public async Task Download_NeverWritesToTheServer()
    {
        _fx.Synced("změněný.jpg", "původní");
        _fx.OnServer("změněný.jpg", "kolega", Recently);
        _fx.OnServer(@"Nová\nový.jpg", "nový");
        _fx.Synced("smazaný.jpg", "foto");
        System.IO.File.Delete(_fx.PcFile("smazaný.jpg"));
        _fx.OnServer("stejný.jpg", "stejný");
        _fx.OnPc("stejný.jpg", "stejný");
        _fx.OnPc("jen na PC.jpg", "můj");
        var server = _fx.Ws.DetailedSnapshot(_fx.Ws.Server);

        var summary = await _fx.DownloadAsync(choose: _ => true);

        Assert.Equal(3, summary.Done);
        Assert.Equal(server, _fx.Ws.DetailedSnapshot(_fx.Ws.Server));
    }

    [Fact]
    public async Task Download_OtherFilesOnThePc_StayAsTheyWere()
    {
        _fx.Synced("změněný.jpg", "původní");
        _fx.OnServer("změněný.jpg", "kolega", Recently);
        _fx.OnPc("jen na PC.jpg", "můj");
        _fx.Synced("upravený na PC.jpg", "původní");
        _fx.OnPc("upravený na PC.jpg", "moje úprava", Recently);
        var others = new[] { _fx.PcFile("jen na PC.jpg"), _fx.PcFile("upravený na PC.jpg") };
        var before = _fx.Ws.DetailedSnapshot(_fx.PcFolder).Where(line => !line.Contains("změněný", StringComparison.Ordinal)).ToList();

        await _fx.DownloadAsync(choose: _ => true);

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.PcFolder).Where(line => !line.Contains("změněný", StringComparison.Ordinal)));
        Assert.All(others, path => Assert.True(System.IO.File.Exists(path)));
    }

    // ------------------------------------------------------------------ Meanwhile (6.3, steps 2 and 5)

    [Fact]
    public async Task Download_CopyChangedOnThePcAfterTheWindow_IsNotOverwritten()
    {
        _fx.Synced("foto.jpg", "původní");
        _fx.OnServer("foto.jpg", "kolega", Recently);
        var service = _fx.OperationService();
        var plan = await _fx.PlanDownloadAsync(service);
        _fx.OnPc("foto.jpg", "uloženo po otevření okna", DateTime.UtcNow);

        var summary = await _fx.ExecuteDownloadAsync(service, [plan]);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("uloženo po otevření okna", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
        Assert.Contains(NotDownloaded("foto.jpg", Strings.Reason_PcCopyChanged), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Download_CopySavedOnThePcWhileTheServerIsRead_IsNotOverwritten()
    {
        _fx.Synced("foto.jpg", "původní");
        _fx.OnServer("foto.jpg", "kolega", Recently);
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderDownloadServerRead)
                _fx.OnPc("foto.jpg", "uloženo během čtení", DateTime.UtcNow);
        };

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("uloženo během čtení", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
        Assert.Contains(NotDownloaded("foto.jpg", Strings.Reason_PcCopyChanged), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Download_CopyDeletedOnThePcAfterTheWindow_DoesNotComeBack()
    {
        _fx.Synced("foto.jpg", "původní");
        _fx.OnServer("foto.jpg", "kolega", Recently);
        var service = _fx.OperationService();
        var plan = await _fx.PlanDownloadAsync(service);
        System.IO.File.Delete(_fx.PcFile("foto.jpg"));

        var summary = await _fx.ExecuteDownloadAsync(service, [plan]);

        Assert.Equal(1, summary.Skipped);
        Assert.False(System.IO.File.Exists(_fx.PcFile("foto.jpg")));
    }

    [Fact]
    public async Task Download_FileAppearedOnThePcAfterTheWindow_IsNotReplaced()
    {
        _fx.OnServer("foto.jpg", "ze serveru");
        var service = _fx.OperationService();
        var plan = await _fx.PlanDownloadAsync(service);
        _fx.OnPc("foto.jpg", "můj nový", DateTime.UtcNow);

        var summary = await _fx.ExecuteDownloadAsync(service, [plan]);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("můj nový", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
        Assert.Contains(NotDownloaded("foto.jpg", Strings.Reason_AppearedOnPc), _fx.Messages);
    }

    [Fact]
    public async Task Download_FileAppearedRightBeforeTheRename_IsNotReplaced()
    {
        _fx.OnServer("foto.jpg", "ze serveru");
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderDownloadRename)
                _fx.OnPc("foto.jpg", "můj nový", DateTime.UtcNow);
        };

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("můj nový", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
        Assert.Contains(NotDownloaded("foto.jpg", Strings.Reason_AppearedOnPc), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
        Assert.Null(_fx.State.FindFolder(_fx.Folder.Id)?.Find("foto.jpg"));
    }

    [Fact]
    public async Task Download_CopyOpenInAnotherProgramAtTheRename_IsSkipped()
    {
        _fx.Synced("foto.jpg", "původní");
        _fx.OnServer("foto.jpg", "kolega", Recently);
        FileStream? held = null;
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.FolderDownloadRename)
                held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        };

        try
        {
            var summary = await _fx.DownloadAsync();

            Assert.Equal(1, summary.Skipped);
            Assert.Contains(NotDownloaded("foto.jpg", Strings.Reason_PcCopyInUse), _fx.Messages);
        }
        finally
        {
            held?.Dispose();
        }

        Assert.Equal("původní", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Download_CopyOpenedOnThePcAfterTheWindow_IsSkipped()
    {
        _fx.Synced("foto.ods", "původní");
        _fx.OnServer("foto.ods", "kolega", Recently);
        var service = _fx.OperationService();
        var plan = await _fx.PlanDownloadAsync(service);
        TempWorkspace.CreateLibreOfficeLock(_fx.PcFile("foto.ods"), "Kája Dvořáček", "PC-KANCELAR");
        var baseline = Baseline("foto.ods");

        var summary = await _fx.ExecuteDownloadAsync(service, [plan]);

        // A lock found right before the write is not read (as in M3): its user is the one remembered from the check, here unknown.
        Assert.Equal(1, summary.Skipped);
        Assert.Equal("původní", System.IO.File.ReadAllText(_fx.PcFile("foto.ods")));
        Assert.Equal(baseline, Baseline("foto.ods"));
        Assert.Contains(_fx.Messages, message => message.StartsWith(NotDownloaded("foto.ods", string.Empty), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Download_ServerChangesWhileReading_WritesNothing()
    {
        _fx.Synced("foto.jpg", "původní");
        _fx.OnServer("foto.jpg", "kolega", Recently);
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderDownloadServerRead)
                _fx.OnServer("foto.jpg", "kolega znovu uložil", DateTime.UtcNow);
        };
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc);

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc));
        Assert.Contains(NotDownloaded("foto.jpg", Strings.Reason_ChangedWhileReading), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Download_FileDeletedOnTheServerAfterTheWindow_IsSkipped()
    {
        _fx.OnServer("foto.jpg", "ze serveru");
        var service = _fx.OperationService();
        var plan = await _fx.PlanDownloadAsync(service);
        System.IO.File.Delete(_fx.ServerFile("foto.jpg"));

        var summary = await _fx.ExecuteDownloadAsync(service, [plan]);

        Assert.Equal(1, summary.Skipped);
        Assert.False(System.IO.File.Exists(_fx.PcFile("foto.jpg")));
        Assert.Contains(NotDownloaded("foto.jpg", Strings.Reason_FileDisappeared), _fx.Messages);
    }

    // ------------------------------------------------------------------ Errors (6.3 and 18)

    public static TheoryData<OperationPoint> StepsBeforeTheRename => new()
    {
        OperationPoint.FolderDownloadFolders,
        OperationPoint.FolderDownloadRecheck,
        OperationPoint.FolderDownloadReadServer,
        OperationPoint.FolderDownloadServerRead,
        OperationPoint.FolderDownloadVerify,
        OperationPoint.FolderDownloadFinalCheck,
        OperationPoint.FolderDownloadRename,
    };

    [Theory]
    [MemberData(nameof(StepsBeforeTheRename))]
    public async Task Download_ErrorInAStep_LeavesTheCopyAndTheBaselineAsTheyWere(OperationPoint failing)
    {
        _fx.Synced("foto.jpg", "původní");
        _fx.OnServer("foto.jpg", "kolega", Recently);
        var baseline = Baseline("foto.jpg");
        var server = _fx.Ws.DetailedSnapshot(_fx.Ws.Server);
        var pc = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc);
        _fx.OnPoint = (point, _) =>
        {
            if (point == failing)
                throw new IOException(Failure);
        };

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Failed);
        Assert.Equal(pc, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc));
        Assert.Equal(baseline, Baseline("foto.jpg"));
        Assert.Equal(server, _fx.Ws.DetailedSnapshot(_fx.Ws.Server));
        Assert.Empty(_fx.TempFilesLeft());
        Assert.Contains(_fx.Entries, entry => entry.Level == LogLevel.Error && entry.Message == NotDownloaded("foto.jpg", Failure));
    }

    [Fact]
    public async Task Download_ErrorAtTheBaseline_LeavesTheCopyNewAndTheBaselineOld()
    {
        _fx.Synced("foto.jpg", "původní");
        _fx.OnServer("foto.jpg", "kolega", Recently);
        var baseline = Baseline("foto.jpg");
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderDownloadBaseline)
                throw new IOException(Failure);
        };

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Failed);
        Assert.Equal("kolega", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
        Assert.Equal(baseline, Baseline("foto.jpg"));
    }

    [Fact]
    public async Task Download_AnErrorInOneFile_DoesNotStopTheOthers_AndSavesTheStateRightAway()
    {
        _fx.OnServer("a.jpg", "a");
        _fx.OnServer("b.jpg", "b");
        _fx.OnServer("c.jpg", "c");
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.FolderDownloadReadServer && path.EndsWith("b.jpg", StringComparison.Ordinal))
                throw new IOException(Failure);
        };

        var summary = await _fx.DownloadAsync(_fx.OperationService(clock: new FixedClock(DateTimeOffset.UtcNow)));

        Assert.Equal(2, summary.Done);
        Assert.Equal(1, summary.Failed);
        Assert.True(System.IO.File.Exists(_fx.PcFile("a.jpg")));
        Assert.False(System.IO.File.Exists(_fx.PcFile("b.jpg")));
        Assert.True(System.IO.File.Exists(_fx.PcFile("c.jpg")));
        Assert.Equal(2, _fx.Saves);
    }

    [Fact]
    public async Task Download_ManyFiles_SaveTheStateOncePerFolder_WhenTheyAreQuick()
    {
        for (var index = 0; index < 5; index++)
            _fx.OnServer($"foto {index}.jpg", $"foto {index}");

        var summary = await _fx.DownloadAsync(_fx.OperationService(clock: new FixedClock(DateTimeOffset.UtcNow)));

        Assert.Equal(5, summary.Done);
        Assert.Equal(1, _fx.Saves);
        Assert.Equal(5, _fx.State.FindFolder(_fx.Folder.Id)!.Files.Count);
    }

    [Fact]
    public async Task Download_FilesThatCouldNotBeChosen_AreReportedAsSkipped()
    {
        _fx.Synced("konflikt.jpg", "původní");
        _fx.OnServer("konflikt.jpg", "kolega", Recently);
        _fx.OnPc("konflikt.jpg", "já, delší", Recently);
        _fx.OnServer("nový.jpg", "nový");

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal(1, summary.Skipped);
        Assert.Contains(NotDownloaded("konflikt.jpg", Strings.Reason_Conflict), _fx.Messages);
        Assert.Equal("já, delší", System.IO.File.ReadAllText(_fx.PcFile("konflikt.jpg")));
    }

    [Fact]
    public async Task Download_MoreThanTenProblems_TheRestGoesOnlyToLogTxt()
    {
        var names = Enumerable.Range(0, 12).Select(index => $"konflikt {index:00}.jpg").ToList();
        foreach (var name in names)
        {
            _fx.Synced(name, "původní");
            _fx.OnServer(name, "kolega", Recently);
            _fx.OnPc(name, "já, delší", Recently);
        }
        _fx.OnServer("nový.jpg", "nový");

        var summary = await _fx.DownloadAsync();

        Assert.Equal(12, summary.Skipped);
        var problems = names.Select(name => NotDownloaded(name, Strings.Reason_Conflict)).ToList();
        Assert.Equal(problems.Take(ServerSyncService.MaxFolderProblems), _fx.Messages.Where(problems.Contains));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderMore, Folder, 2), _fx.Messages);
    }

    // ------------------------------------------------------------------ The working folders (rule 5b) and the temporary mode

    [Fact]
    public async Task Download_WorkingFoldersOnAServerNow_WritesNothing()
    {
        _fx.Settings.WorkingFoldersOnNas = true;
        _fx.OnServer("foto.jpg", "nový");
        var service = _fx.OperationService();
        var plan = await service.PlanDownloadAsync([], _fx.Folders, _fx.State, cancellationToken: TestContext.Current.CancellationToken);
        var everything = _fx.Ws.Snapshot();

        // The root folder is on the network now and its server cannot be found out.
        _fx.Group.PcRoot = @"Q:\UKÁZKA 1";
        _fx.Drives.Network("Q", null);
        var summary = await _fx.ExecuteDownloadAsync(service, plan.Folders);

        Assert.True(summary.NotStarted);
        Assert.Equal(everything, _fx.Ws.Snapshot());
        Assert.Contains(_fx.Entries, entry => entry.Level == LogLevel.Error && entry.Message.EndsWith(Strings.Log_OperationNotStarted[4..], StringComparison.Ordinal));
    }

    [Fact]
    public async Task Download_InTheTemporaryMode_WritesToTheNas_WithItsTexts()
    {
        _fx.Settings.WorkingFoldersOnNas = true;
        _fx.Group.PcRoot = Path.Combine(_fx.Ws.Nas, "UKÁZKA 1");
        _fx.Synced("smazaný.jpg", "foto");
        System.IO.File.Delete(_fx.PcFile("smazaný.jpg"));
        _fx.OnServer(@"Nová\foto.jpg", "nový");

        var summary = await _fx.DownloadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal("nový", System.IO.File.ReadAllText(Path.Combine(_fx.Ws.Nas, "UKÁZKA 1", Folder, "Nová", "foto.jpg")));
        Assert.Empty(Directory.GetFileSystemEntries(_fx.Ws.Pc));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderCreatedOnPc_OnNas, Folder, "Nová"), _fx.Messages);
        Assert.Contains(TextFormat.Format(Strings.Log_FolderDeletedOnPc_OnNas, Folder, 1), _fx.Messages);
    }

    [Fact]
    public async Task Download_InTheTemporaryMode_ACopyChangedOnTheNas_IsNotOverwritten()
    {
        _fx.Settings.WorkingFoldersOnNas = true;
        _fx.Group.PcRoot = Path.Combine(_fx.Ws.Nas, "UKÁZKA 1");
        _fx.Synced("foto.jpg", "původní");
        _fx.OnServer("foto.jpg", "kolega", Recently);
        var service = _fx.OperationService();
        var plan = await _fx.PlanDownloadAsync(service);
        _fx.OnPc("foto.jpg", "upraveno na NAS", DateTime.UtcNow);

        var summary = await _fx.ExecuteDownloadAsync(service, [plan]);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("upraveno na NAS", System.IO.File.ReadAllText(_fx.PcFile("foto.jpg")));
        Assert.Contains(NotDownloaded("foto.jpg", Strings.Reason_PcCopyChanged_OnNas), _fx.Messages);
    }

    // ------------------------------------------------------------------ The progress (10)

    [Fact]
    public async Task Download_TheProgressNamesTheFolder()
    {
        _fx.OnServer("a.jpg", "a");
        _fx.OnServer("b.jpg", "b");
        var reported = new List<OperationProgress>();
        var service = _fx.OperationService();
        var plan = await service.PlanDownloadAsync([], _fx.Folders, _fx.State, cancellationToken: TestContext.Current.CancellationToken);
        var choices = plan.Folders.Select(folder => new FolderDownloadChoice(folder, folder.Files)).ToList();

        await service.ExecuteDownloadAsync([], choices, _fx.State, _fx.Settings, _fx.Drives, _fx.Log, _fx.SaveState, new SyncProgress(reported.Add), TestContext.Current.CancellationToken);

        Assert.Equal(new[] { new OperationProgress(1, OperationPhase.Working, Folder), new OperationProgress(2, OperationPhase.Working, Folder) }, reported);
    }

    private sealed class SyncProgress(Action<OperationProgress> report) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => report(value);
    }
}
