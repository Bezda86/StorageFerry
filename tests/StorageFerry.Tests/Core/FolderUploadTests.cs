// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using System.Text.Json;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Upload of the managed folders (docs/rozbor_m3b.md, 7, 8 and 18): what the preparation offers, the new files and only
/// the subfolders of the window (never the managed or the main folder), the overwrite without a backup, nothing deleted
/// or moved, an error in each step leaves the server byte for byte as it was, a colleague who opens, saves or creates the
/// file after the confirmation, and that the PC is only read. All in a TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class FolderUploadTests : IDisposable
{
    private const string Folder = "Nabídky";
    private const string Failure = "The network name is no longer available.";

    private readonly FolderFixture _fx = new(Folder);

    public void Dispose() => _fx.Dispose();

    private static DateTime Recently => DateTime.UtcNow.AddMinutes(-5);

    private static FolderUploadFile File(FolderUploadItem? plan, string relativePath) =>
        Assert.IsType<FolderUploadItem>(plan).Files.Single(file => file.RelativePath == relativePath);

    private FolderSyncState FolderState => _fx.State.FindFolder(_fx.Folder.Id)!;

    private string Baseline(string relativePath) =>
        JsonSerializer.Serialize(_fx.State.FindFolder(_fx.Folder.Id)?.Find(relativePath));

    private static string NotUploaded(string relativePath, string reason) =>
        TextFormat.Format(Strings.Log_FolderNotUploaded, Folder, relativePath, reason);

    private static string Local(DateTime utc) => utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private List<string> ServerSnapshot() => _fx.Ws.DetailedSnapshot(_fx.Ws.Server);

    /// <summary>A file on both sides with its baseline, then saved again on the PC.</summary>
    private void ChangedOnPc(string relativePath, string original = "původní", string changed = "moje úprava")
    {
        _fx.Synced(relativePath, original);
        _fx.OnPc(relativePath, changed, Recently);
    }

    // ------------------------------------------------------------------ The preparation (7.1 and 7.2)

    [Fact]
    public async Task Plan_NewAndChangedAreChecked_DeletedOnTheServerIsNot_TheRestIsNotOffered()
    {
        _fx.Synced("změněný.pdf", "původní");
        var saved = new DateTime(2026, 12, 8, 9, 15, 0, DateTimeKind.Utc);
        _fx.OnPc("změněný.pdf", "moje úprava", saved);
        _fx.OnPc(@"Rýmy\Nová\Nabídka R-12.pdf", "nová");
        _fx.Synced("smazaný na serveru.pdf", "obj");
        System.IO.File.Delete(_fx.ServerFile("smazaný na serveru.pdf"));
        _fx.Synced("smazaný na PC.pdf", "obj");
        System.IO.File.Delete(_fx.PcFile("smazaný na PC.pdf"));
        _fx.Synced("beze změny.pdf", "stejný");
        _fx.Synced("změněný na serveru.pdf", "původní");
        _fx.OnServer("změněný na serveru.pdf", "kolega upravil", Recently);
        _fx.OnServer("jen na serveru.pdf", "kolegův");

        var plan = await _fx.PlanUploadAsync();

        Assert.NotNull(plan);
        Assert.True(plan.CanUpload);
        Assert.True(plan.HasWork);
        Assert.Equal(3, plan.Files.Count);
        var changed = File(plan, "změněný.pdf");
        Assert.Equal(FolderUploadAction.Changed, changed.Action);
        Assert.True(changed.SelectedByDefault);
        Assert.Equal(TextFormat.Format(Strings.Upload_Folder_SavedOnPc, Local(saved)), changed.Note);
        Assert.Equal(_fx.ServerFile("změněný.pdf"), changed.Target);
        Assert.Empty(changed.NewFolders);
        var added = File(plan, @"Rýmy\Nová\Nabídka R-12.pdf");
        Assert.Equal(FolderUploadAction.New, added.Action);
        Assert.True(added.SelectedByDefault);
        Assert.Null(added.Note);
        Assert.Equal(new[] { "Rýmy", @"Rýmy\Nová" }, added.NewFolders);
        var returned = File(plan, "smazaný na serveru.pdf");
        Assert.Equal(FolderUploadAction.Return, returned.Action);
        Assert.False(returned.SelectedByDefault);
        Assert.Equal(1, plan.DeletedOnPc);
    }

    [Fact]
    public async Task Plan_ConflictAndOpenFiles_CannotBeChosen()
    {
        _fx.Synced("konflikt.pdf", "původní");
        _fx.OnServer("konflikt.pdf", "kolega", Recently);
        _fx.OnPc("konflikt.pdf", "já, delší", Recently);
        ChangedOnPc("na PC.ods");
        TempWorkspace.CreateLibreOfficeLock(_fx.PcFile("na PC.ods"), "Kája Dvořáček", "PC-KANCELAR");
        ChangedOnPc("na serveru.ods");
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile("na serveru.ods"), "Jana Dvořáková", "PC-SKLEP");

        var plan = await _fx.PlanUploadAsync();

        Assert.NotNull(plan);
        Assert.False(plan.HasWork);
        Assert.Equal(3, plan.Count(FolderUploadAction.Blocked));
        var conflict = File(plan, "konflikt.pdf");
        Assert.True(conflict.IsConflict);
        Assert.False(conflict.SelectedByDefault);
        var onPc = File(plan, "na PC.ods");
        Assert.False(onPc.IsConflict);
        Assert.Contains("Kája Dvořáček", onPc.Blocked, StringComparison.Ordinal);
        Assert.StartsWith(Strings.Upload_Folder_InUseOnPc.Split("{0}")[0], onPc.Blocked, StringComparison.Ordinal);
        var onServer = File(plan, "na serveru.ods");
        Assert.Contains("Jana Dvořáková", onServer.Blocked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_FolderWithoutChanges_IsNotShown()
    {
        _fx.Synced("a.pdf", "a");
        _fx.OnServer("jen na serveru.pdf", "kolegův");

        var plan = await _fx.PrepareUploadAsync();

        Assert.Empty(plan.Folders);
        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public async Task Plan_SameFilesWithoutBaseline_GoWithAFolderThatHasWork()
    {
        _fx.OnServer("převzatý.pdf", "stejný");
        _fx.OnPc("převzatý.pdf", "stejný");
        Assert.Empty((await _fx.PrepareUploadAsync()).Folders);

        _fx.OnPc("nový.pdf", "nový");
        var plan = await _fx.PlanUploadAsync();

        var baseline = File(plan, "převzatý.pdf");
        Assert.Equal(FolderUploadAction.Baseline, baseline.Action);
        Assert.False(baseline.SelectedByDefault);
    }

    [Fact]
    public async Task Plan_NotCompared_IsNotOffered()
    {
        _fx.OnServer("obj.pdf", "stejný obsah", FolderFixture.Earlier);
        _fx.OnPc("obj.pdf", "stejný obsah", FolderFixture.Earlier.AddHours(1));

        var plan = await _fx.PrepareUploadAsync();

        Assert.Empty(plan.Folders);
    }

    [Fact]
    public async Task Plan_FolderMissingOnTheServer_CannotBeUploaded()
    {
        _fx.OnPc("nový.pdf", "nový");
        Directory.Delete(_fx.ServerFolder);

        var plan = await _fx.PlanUploadAsync();

        Assert.NotNull(plan);
        Assert.False(plan.CanUpload);
        Assert.Equal(Strings.Upload_Folder_Missing, plan.Blocked);
        Assert.Empty(plan.Files);
    }

    [Fact]
    public async Task Plan_MainFolderMissingOnTheServer_SaysSoAsTheCheck()
    {
        _fx.OnPc("nový.pdf", "nový");
        Directory.Delete(_fx.Group.ServerRoot, recursive: true);

        var plan = await _fx.PlanUploadAsync();

        Assert.NotNull(plan);
        Assert.False(plan.CanUpload);
        Assert.Equal(plan.Check.Detail, plan.Blocked);
        Assert.NotEqual(Strings.Upload_Folder_Missing, plan.Blocked);
    }

    [Fact]
    public async Task Plan_InTheTemporaryMode_TheNoteSaysNas()
    {
        _fx.Settings.WorkingFoldersOnNas = true;
        _fx.Group.PcRoot = Path.Combine(_fx.Ws.Nas, "UKÁZKA 1");
        _fx.Synced("obj.pdf", "původní");
        var saved = new DateTime(2026, 12, 8, 9, 15, 0, DateTimeKind.Utc);
        _fx.OnPc("obj.pdf", "moje úprava", saved);

        var plan = await _fx.PlanUploadAsync();

        Assert.Equal(TextFormat.Format(Strings.Upload_Folder_SavedOnPc_OnNas, Local(saved)), File(plan, "obj.pdf").Note);
    }

    [Fact]
    public async Task Plan_OnlyReads()
    {
        ChangedOnPc("změněný.pdf");
        _fx.OnPc(@"Nová\nový.pdf", "nový");
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Server, _fx.Ws.Pc);

        await _fx.PlanUploadAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Server, _fx.Ws.Pc));
    }

    // ------------------------------------------------------------------ The upload (7.3)

    [Fact]
    public async Task Upload_NewFile_InNewSubfolders_WithTheTimeOfThePc_AndRecordsTheBaseline()
    {
        _fx.Synced("starý.pdf", "obj");
        var saved = new DateTime(2026, 12, 8, 10, 15, 0, DateTimeKind.Utc);
        var copy = _fx.OnPc(@"Rýmy\Nová\Nabídka R-12.pdf", "nová nabídka", saved);

        var summary = await _fx.UploadAsync();

        var server = _fx.ServerFile(@"Rýmy\Nová\Nabídka R-12.pdf");
        Assert.Equal(1, summary.Done);
        Assert.Equal("nová nabídka", System.IO.File.ReadAllText(server));
        Assert.Equal(saved, System.IO.File.GetLastWriteTimeUtc(server));
        var baseline = FolderState.Find(@"Rýmy\Nová\Nabídka R-12.pdf")!;
        Assert.True(baseline.IsComplete);
        Assert.Equal(saved, baseline.ServerLastWriteUtc);
        Assert.Equal(new FileInfo(server).Length, baseline.ServerLength);
        Assert.Equal(saved, baseline.PcLastWriteUtc);
        Assert.Equal(new FileInfo(copy).Length, baseline.PcLength);
        Assert.Equal(FileOps.ComputeHash(copy), baseline.Hash);
        Assert.NotNull(FolderState.LastUploadUtc);
        Assert.Equal(1, _fx.Saves);

        var messages = _fx.Messages.ToList();
        var first = messages.IndexOf(TextFormat.Format(Strings.Log_FolderCreated, _fx.ServerFile("Rýmy")));
        var second = messages.IndexOf(TextFormat.Format(Strings.Log_FolderCreated, _fx.ServerFile(@"Rýmy\Nová")));
        var uploaded = messages.IndexOf(TextFormat.Format(Strings.Log_FolderUploaded, Folder, TextFormat.Format(Strings.Log_Part_New, 1), _fx.ServerFolder));
        Assert.True(first >= 0 && first < second && second < uploaded, string.Join(Environment.NewLine, messages));
        Assert.DoesNotContain(messages, message => message.Contains("Nabídka R-12.pdf →", StringComparison.Ordinal));
        Assert.Empty(_fx.TempFilesLeft());

        var check = await _fx.CheckAsync();
        Assert.Equal(ManagedFolderState.Unchanged, check.State);
    }

    [Fact]
    public async Task Upload_ChangedFile_OverwritesTheServerWithoutABackup_TheBackupOnTheServerStays()
    {
        ChangedOnPc("obj.pdf");
        var backupFolder = Path.Combine(_fx.Group.ServerRoot, _fx.Settings.EffectiveFolderNames.ServerBackup.Trim());
        TempWorkspace.WriteFile(Path.Combine(backupFolder, "Seznam_2026-12-01.ods"), "stará záloha", FolderFixture.Earlier);
        var backups = _fx.Ws.DetailedSnapshot(backupFolder);

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal("moje úprava", System.IO.File.ReadAllText(_fx.ServerFile("obj.pdf")));
        var inFolder = Directory.GetFileSystemEntries(_fx.ServerFolder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(_fx.ServerFolder, path));
        Assert.Equal(new[] { "obj.pdf" }, inFolder);
        Assert.Equal(backups, _fx.Ws.DetailedSnapshot(backupFolder));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderUploaded, Folder, TextFormat.Format(Strings.Log_Part_Overwritten, 1), _fx.ServerFolder), _fx.Messages);
        Assert.Equal(FileOps.ComputeHash(_fx.PcFile("obj.pdf")), FolderState.Find("obj.pdf")!.Hash);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_DeletedOnTheServer_ComesBackOnlyWhenChecked()
    {
        _fx.Synced("obj.pdf", "obj");
        System.IO.File.Delete(_fx.ServerFile("obj.pdf"));
        _fx.OnPc("nový.pdf", "nový");

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Done);
        Assert.False(System.IO.File.Exists(_fx.ServerFile("obj.pdf")));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderDeletedOnServer, Folder, 1), _fx.Messages);

        _fx.Entries.Clear();
        summary = await _fx.UploadAsync(choose: file => file.Action == FolderUploadAction.Return);

        Assert.Equal(1, summary.Done);
        Assert.Equal("obj", System.IO.File.ReadAllText(_fx.ServerFile("obj.pdf")));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderUploaded, Folder, TextFormat.Format(Strings.Log_Part_Returned, 1), _fx.ServerFolder), _fx.Messages);
        Assert.DoesNotContain(TextFormat.Format(Strings.Log_FolderDeletedOnServer, Folder, 1), _fx.Messages);
    }

    [Fact]
    public async Task Upload_DeletedOnThePc_StaysOnTheServer()
    {
        _fx.Synced("obj.pdf", "obj");
        System.IO.File.Delete(_fx.PcFile("obj.pdf"));
        _fx.OnPc("nový.pdf", "nový");
        var before = _fx.Ws.DetailedSnapshot(_fx.ServerFolder);

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.ServerFolder).Where(line => !line.Contains("nový.pdf", StringComparison.Ordinal)));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderDeletedOnPc, Folder, 1), _fx.Messages);
        Assert.NotNull(FolderState.Find("obj.pdf"));
    }

    [Fact]
    public async Task Upload_OnlyTheSubfoldersOfTheCheckedFiles_AreCreated()
    {
        _fx.OnPc(@"A\B\první.pdf", "1");
        _fx.OnPc(@"C\druhý.pdf", "2");

        var summary = await _fx.UploadAsync(choose: file => file.RelativePath.StartsWith('A'));

        Assert.Equal(1, summary.Done);
        Assert.True(Directory.Exists(_fx.ServerFile(@"A\B")));
        Assert.False(Directory.Exists(_fx.ServerFile("C")));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderCreated, _fx.ServerFile("A")), _fx.Messages);
        Assert.Contains(TextFormat.Format(Strings.Log_FolderCreated, _fx.ServerFile(@"A\B")), _fx.Messages);
    }

    [Fact]
    public async Task Upload_SameFilesWithoutBaseline_GetTheirBaselines_WithoutWriting()
    {
        _fx.OnServer("převzatý.pdf", "stejný");
        _fx.OnPc("převzatý.pdf", "stejný");
        _fx.OnPc("nový.pdf", "nový");
        var server = _fx.Ws.DetailedSnapshot(_fx.ServerFolder);

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal(server, _fx.Ws.DetailedSnapshot(_fx.ServerFolder).Where(line => !line.Contains("nový.pdf", StringComparison.Ordinal)));
        Assert.Equal(FileOps.ComputeHash(_fx.PcFile("převzatý.pdf")), FolderState.Find("převzatý.pdf")!.Hash);
        Assert.Contains(TextFormat.Format(Strings.Log_FolderBaselines, Folder, 1), _fx.Messages);
    }

    [Fact]
    public async Task Upload_TheManagedFolderDeletedAfterTheWindow_IsNotCreated()
    {
        _fx.OnPc(@"Nová\nový.pdf", "nový");
        var service = _fx.OperationService();
        var plan = await _fx.PrepareUploadAsync(service);
        Directory.Delete(_fx.ServerFolder, recursive: true);

        var summary = await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc);

        Assert.Equal(1, summary.Skipped);
        Assert.False(Directory.Exists(_fx.ServerFolder));
        Assert.Contains(TextFormat.Format(Strings.Log_Upload_Skipped, Folder, Strings.Upload_Folder_Missing), _fx.Messages);
    }

    [Fact]
    public async Task Upload_TheMainFolderDeletedAfterTheWindow_IsNotCreated()
    {
        _fx.OnPc("nový.pdf", "nový");
        var service = _fx.OperationService();
        var plan = await _fx.PrepareUploadAsync(service);
        Directory.Delete(_fx.Group.ServerRoot, recursive: true);

        var summary = await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc);

        Assert.Equal(1, summary.Skipped);
        Assert.False(Directory.Exists(_fx.Group.ServerRoot));
    }

    [Fact]
    public async Task Upload_ASubfolderDeletedAfterTheWindow_IsNotCreatedAgain()
    {
        _fx.Synced(@"Román\starý.pdf", "obj");
        _fx.OnPc(@"Román\nový.pdf", "nový");
        _fx.OnPc(@"Román\Nová\další.pdf", "další");
        var service = _fx.OperationService();
        var plan = await _fx.PrepareUploadAsync(service);
        Directory.Delete(_fx.ServerFile("Román"), recursive: true);

        var summary = await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc);

        var reason = TextFormat.Format(Strings.Reason_ServerFolderMissing, _fx.ServerFile("Román"));
        Assert.Equal(2, summary.Skipped);
        Assert.False(Directory.Exists(_fx.ServerFile("Román")));
        Assert.Contains(NotUploaded(@"Román\nový.pdf", reason), _fx.Messages);
        Assert.Contains(NotUploaded(@"Román\Nová\další.pdf", reason), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_NeverWritesOnThePc()
    {
        ChangedOnPc("změněný.pdf");
        _fx.OnPc(@"Nová\nový.pdf", "nový");
        _fx.Synced("smazaný.pdf", "obj");
        System.IO.File.Delete(_fx.ServerFile("smazaný.pdf"));
        var pc = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc);

        var summary = await _fx.UploadAsync(choose: _ => true);

        Assert.Equal(3, summary.Done);
        Assert.Equal(pc, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc));
    }

    [Fact]
    public async Task Upload_NothingOnTheServerIsDeletedOrMoved()
    {
        ChangedOnPc("změněný.pdf");
        _fx.Synced("smazaný na PC.pdf", "obj");
        System.IO.File.Delete(_fx.PcFile("smazaný na PC.pdf"));
        _fx.OnServer("jen na serveru.pdf", "kolegův");
        _fx.Synced(@"Román\beze změny.pdf", "stejný");
        var others = ServerSnapshot().Where(line => !line.Contains("změněný.pdf", StringComparison.Ordinal)).ToList();

        var summary = await _fx.UploadAsync(choose: _ => true);

        Assert.Equal(1, summary.Done);
        Assert.Equal(others, ServerSnapshot().Where(line => !line.Contains("změněný.pdf", StringComparison.Ordinal)));
    }

    // ------------------------------------------------------------------ The check right before the write and colleagues (8)

    [Fact]
    public async Task Upload_FileSavedOnTheServerAfterTheWindow_IsNotOverwritten()
    {
        ChangedOnPc("obj.pdf");
        var service = _fx.OperationService();
        var plan = await _fx.PrepareUploadAsync(service);
        var saved = DateTime.UtcNow.AddMinutes(-1);
        _fx.OnServer("obj.pdf", "kolega uložil", saved);
        var baseline = Baseline("obj.pdf");

        var summary = await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("kolega uložil", System.IO.File.ReadAllText(_fx.ServerFile("obj.pdf")));
        Assert.Equal(saved, System.IO.File.GetLastWriteTimeUtc(_fx.ServerFile("obj.pdf")));
        Assert.Equal(baseline, Baseline("obj.pdf"));
        Assert.Contains(NotUploaded("obj.pdf", TextFormat.Format(Strings.Reason_ServerChangedMeanwhile, Local(saved))), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_ColleagueSavesTheFileAfterTheConfirmation_IsNotOverwritten()
    {
        ChangedOnPc("obj.pdf");
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderUploadFinalCheck)
                _fx.OnServer("obj.pdf", "kolega uložil", DateTime.UtcNow.AddMinutes(-1));
        };

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("kolega uložil", System.IO.File.ReadAllText(_fx.ServerFile("obj.pdf")));
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_ColleagueOpensTheFileAfterTheConfirmation_IsNotWritten()
    {
        ChangedOnPc("obj.ods");
        var server = _fx.Ws.DetailedSnapshot(_fx.ServerFolder);
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderUploadFinalCheck)
                TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile("obj.ods"), "Kája Novák", "PC-SKLEP");
        };

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(server, _fx.Ws.DetailedSnapshot(_fx.ServerFolder).Where(line => !line.Contains(".~lock.", StringComparison.Ordinal)));
        // Right before the write the content of a lock is not read: the check did not see this one, so the user is unknown.
        Assert.Contains(_fx.Messages, message => message.StartsWith(NotUploaded("obj.ods", string.Empty), StringComparison.Ordinal)
            && message.Contains(Strings.Lock_UnknownUser, StringComparison.Ordinal));
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_ColleagueCreatesTheFileAfterTheConfirmation_IsNotReplaced()
    {
        _fx.OnPc("obj.pdf", "můj nový");
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderUploadFinalCheck)
                _fx.OnServer("obj.pdf", "kolegův nový", DateTime.UtcNow);
        };

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("kolegův nový", System.IO.File.ReadAllText(_fx.ServerFile("obj.pdf")));
        Assert.Contains(NotUploaded("obj.pdf", Strings.Reason_AppearedOnServer), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_FileCreatedRightBeforeTheRename_IsNotReplaced()
    {
        _fx.OnPc("obj.pdf", "můj nový");
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderUploadRename)
                _fx.OnServer("obj.pdf", "kolegův nový", DateTime.UtcNow);
        };

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("kolegův nový", System.IO.File.ReadAllText(_fx.ServerFile("obj.pdf")));
        Assert.Contains(NotUploaded("obj.pdf", Strings.Reason_AppearedOnServer), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
        Assert.Null(_fx.State.FindFolder(_fx.Folder.Id)?.Find("obj.pdf"));
    }

    [Fact]
    public async Task Upload_TargetHeldOpen_IsTriedThreeTimes_ThenSkipped()
    {
        ChangedOnPc("obj.pdf");
        var server = _fx.Ws.DetailedSnapshot(_fx.ServerFolder);
        FileStream? holder = null;
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.FolderUploadRename)
                holder ??= new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        };

        try
        {
            var summary = await _fx.UploadAsync();
            Assert.Equal(1, summary.Skipped);
        }
        finally
        {
            holder?.Dispose();
        }

        Assert.Equal(3, _fx.Points.Count(p => p.Point == OperationPoint.FolderUploadRename));
        Assert.Equal(3, _fx.Points.Count(p => p.Point == OperationPoint.FolderUploadFinalCheck));
        Assert.Equal(server, _fx.Ws.DetailedSnapshot(_fx.ServerFolder));
        Assert.Contains(NotUploaded("obj.pdf", Strings.Reason_TargetInUse), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_TargetReleasedAfterTheFirstAttempt_IsUploaded()
    {
        ChangedOnPc("obj.pdf");
        FileStream? holder = null;
        _fx.OnPoint = (point, path) =>
        {
            if (point != OperationPoint.FolderUploadRename)
                return;
            if (holder is null)
                holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            else
                holder.Dispose();
        };

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal("moje úprava", System.IO.File.ReadAllText(_fx.ServerFile("obj.pdf")));
    }

    [Fact]
    public async Task Upload_CopyChangedOnThePcWhileReading_IsNotUploaded()
    {
        ChangedOnPc("obj.pdf");
        var server = ServerSnapshot();
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderUploadPcRead)
                _fx.OnPc("obj.pdf", "uloženo během čtení", DateTime.UtcNow);
        };

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(server, ServerSnapshot());
        Assert.Contains(NotUploaded("obj.pdf", Strings.Reason_PcCopyChangedWhileReading), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_CopyOpenedOnThePcAfterTheWindow_IsSkipped()
    {
        ChangedOnPc("obj.ods");
        var service = _fx.OperationService();
        var plan = await _fx.PrepareUploadAsync(service);
        TempWorkspace.CreateLibreOfficeLock(_fx.PcFile("obj.ods"), "Kája Dvořáček", "PC-KANCELAR");
        var server = ServerSnapshot();

        var summary = await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(server, ServerSnapshot());
        Assert.Contains(_fx.Messages, message => message.StartsWith(NotUploaded("obj.ods", string.Empty), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Upload_CopyOpenedOnThePcAfterTheWindow_CreatesNoSubfolder()
    {
        _fx.OnPc(@"Nová\obj.ods", "nový");
        var service = _fx.OperationService();
        var plan = await _fx.PrepareUploadAsync(service);
        TempWorkspace.CreateLibreOfficeLock(_fx.PcFile(@"Nová\obj.ods"), "Kája Dvořáček", "PC-KANCELAR");
        var server = ServerSnapshot();

        var summary = await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(server, ServerSnapshot());
        Assert.False(Directory.Exists(_fx.ServerFile("Nová")));
    }

    [Fact]
    public async Task Upload_CopyDeletedOnThePcAfterTheWindow_IsSkipped()
    {
        ChangedOnPc("obj.pdf");
        var service = _fx.OperationService();
        var plan = await _fx.PrepareUploadAsync(service);
        System.IO.File.Delete(_fx.PcFile("obj.pdf"));
        var server = ServerSnapshot();

        var summary = await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(server, ServerSnapshot());
        Assert.Contains(NotUploaded("obj.pdf", Strings.Reason_PcCopyMissing), _fx.Messages);
    }

    [Fact]
    public async Task Upload_FilesThatCouldNotBeChosen_AreReportedAsSkipped()
    {
        _fx.Synced("konflikt.pdf", "původní");
        _fx.OnServer("konflikt.pdf", "kolega", Recently);
        _fx.OnPc("konflikt.pdf", "já, delší", Recently);
        _fx.OnPc("nový.pdf", "nový");

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal(1, summary.Skipped);
        Assert.Contains(NotUploaded("konflikt.pdf", Strings.Reason_Conflict), _fx.Messages);
        Assert.Equal("kolega", System.IO.File.ReadAllText(_fx.ServerFile("konflikt.pdf")));
    }

    // ------------------------------------------------------------------ Errors (7.3 and 18)

    public static TheoryData<OperationPoint> StepsBeforeTheRename => new()
    {
        OperationPoint.FolderUploadRecheck,
        OperationPoint.FolderUploadFolders,
        OperationPoint.FolderUploadReadPc,
        OperationPoint.TempWritten,
        OperationPoint.FolderUploadPcRead,
        OperationPoint.FolderUploadVerify,
        OperationPoint.FolderUploadFinalCheck,
        OperationPoint.FolderUploadRename,
    };

    [Theory]
    [MemberData(nameof(StepsBeforeTheRename))]
    public async Task Upload_ErrorInAStep_LeavesTheServerByteForByteAsItWas(OperationPoint failing)
    {
        ChangedOnPc("obj.pdf");
        var baseline = Baseline("obj.pdf");
        var server = ServerSnapshot();
        var pc = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc);
        _fx.OnPoint = (point, _) =>
        {
            if (point == failing)
                throw new IOException(Failure);
        };

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Failed);
        Assert.Equal(server, ServerSnapshot());
        Assert.Equal(pc, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc));
        Assert.Equal(baseline, Baseline("obj.pdf"));
        Assert.Empty(_fx.TempFilesLeft());
        Assert.Contains(_fx.Entries, entry => entry.Level == LogLevel.Error && entry.Message == NotUploaded("obj.pdf", Failure));
    }

    [Fact]
    public async Task Upload_ErrorWhileCreatingASubfolder_CreatesNothing()
    {
        _fx.OnPc(@"Nová\nový.pdf", "nový");
        var server = ServerSnapshot();
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderCreate)
                throw new IOException(Failure);
        };

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Failed);
        Assert.Equal(server, ServerSnapshot());
        Assert.Contains(NotUploaded(@"Nová\nový.pdf", Failure), _fx.Messages);
    }

    /// <summary>A crash after the rename (4.1): the baseline is not saved, the next check shows Unchanged and the next operation saves it.</summary>
    [Fact]
    public async Task Upload_ErrorAtTheBaseline_TheNextCheckIsUnchanged_AndTheNextUploadSavesIt()
    {
        ChangedOnPc("obj.pdf");
        var baseline = Baseline("obj.pdf");
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderUploadBaseline)
                throw new IOException(Failure);
        };

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Failed);
        Assert.Equal("moje úprava", System.IO.File.ReadAllText(_fx.ServerFile("obj.pdf")));
        Assert.Equal(baseline, Baseline("obj.pdf"));

        var file = Assert.Single((await _fx.CheckAsync()).Files);
        Assert.Equal(FolderFileState.Unchanged, file.State);
        Assert.True(file.NeedsBaseline);

        _fx.OnPoint = null;
        _fx.OnPc("nový.pdf", "nový");
        await _fx.UploadAsync();

        Assert.Equal(FileOps.ComputeHash(_fx.PcFile("obj.pdf")), FolderState.Find("obj.pdf")!.Hash);
        Assert.All((await _fx.CheckAsync()).Files, checkedFile => Assert.False(checkedFile.NeedsBaseline));
    }

    [Fact]
    public async Task Upload_AnErrorInOneFile_DoesNotStopTheOthers_AndSavesTheStateRightAway()
    {
        _fx.OnPc("a.pdf", "a");
        _fx.OnPc("b.pdf", "b");
        _fx.OnPc("c.pdf", "c");
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.FolderUploadReadPc && path.EndsWith("b.pdf", StringComparison.Ordinal))
                throw new IOException(Failure);
        };

        var summary = await _fx.UploadAsync(_fx.OperationService(clock: new FixedClock(DateTimeOffset.UtcNow)));

        Assert.Equal(2, summary.Done);
        Assert.Equal(1, summary.Failed);
        Assert.True(System.IO.File.Exists(_fx.ServerFile("a.pdf")));
        Assert.False(System.IO.File.Exists(_fx.ServerFile("b.pdf")));
        Assert.True(System.IO.File.Exists(_fx.ServerFile("c.pdf")));
        Assert.Equal(2, _fx.Saves);
    }

    // ------------------------------------------------------------------ The gap, the working folders and the temporary mode

    [Fact]
    public async Task Upload_WaitsForTheGapOnce_ForAllFolders()
    {
        _fx.AddFolder("Originals");
        _fx.OnPc("nový.pdf", "nový");
        TempWorkspace.WriteFile(Path.Combine(_fx.Group.PcRoot, "Originals", "foto.jpg"), "foto", FolderFixture.Earlier);
        var gap = TimeSpan.FromMilliseconds(700);
        var service = _fx.OperationService(finalCheckGap: gap);
        var plan = await _fx.PrepareUploadAsync(service);
        Assert.Equal(2, plan.Folders.Count);
        var checks = new List<DateTime>();
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.FolderUploadFinalCheck)
                checks.Add(DateTime.UtcNow);
        };
        var reported = new List<OperationProgress>();

        var summary = await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc, progress: new SyncProgress(reported.Add));

        Assert.Equal(2, summary.Done);
        Assert.Equal(2, checks.Count);
        Assert.All(checks, time => Assert.True(time - plan.PreparedAtUtc >= gap - TimeSpan.FromMilliseconds(20), $"{time - plan.PreparedAtUtc}"));
        Assert.Equal(new OperationProgress(1, OperationPhase.FinalCheck, Folder), Assert.Single(reported, progress => progress.Phase == OperationPhase.FinalCheck));
    }

    [Fact]
    public async Task Upload_TheProgressNamesTheFolder()
    {
        _fx.OnPc("a.pdf", "a");
        _fx.OnPc("b.pdf", "b");
        var reported = new List<OperationProgress>();
        var service = _fx.OperationService();
        var plan = await _fx.PrepareUploadAsync(service);

        await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc, progress: new SyncProgress(reported.Add));

        Assert.Equal(new[] { new OperationProgress(1, OperationPhase.Working, Folder), new OperationProgress(2, OperationPhase.Working, Folder) }, reported);
    }

    [Fact]
    public async Task Upload_WorkingFoldersOnAServerNow_WritesNothing()
    {
        _fx.Settings.WorkingFoldersOnNas = true;
        _fx.OnPc("nový.pdf", "nový");
        var service = _fx.OperationService();
        var plan = await _fx.PrepareUploadAsync(service);
        var everything = _fx.Ws.Snapshot();

        // The root folder is on the network now and its server cannot be found out.
        _fx.Group.PcRoot = @"Q:\UKÁZKA 1";
        _fx.Drives.Network("Q", null);
        var summary = await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc);

        Assert.True(summary.NotStarted);
        Assert.Equal(everything, _fx.Ws.Snapshot());
        Assert.Contains(_fx.Entries, entry => entry.Level == LogLevel.Error && entry.Message.EndsWith(Strings.Log_OperationNotStarted[4..], StringComparison.Ordinal));
    }

    [Fact]
    public async Task Upload_InTheTemporaryMode_ReadsTheNas_WithItsTexts()
    {
        _fx.Settings.WorkingFoldersOnNas = true;
        _fx.Group.PcRoot = Path.Combine(_fx.Ws.Nas, "UKÁZKA 1");
        _fx.Synced("smazaný.pdf", "obj");
        System.IO.File.Delete(_fx.PcFile("smazaný.pdf"));
        _fx.OnPc(@"Nová\nový.pdf", "nový z NAS");

        var summary = await _fx.UploadAsync();

        Assert.Equal(1, summary.Done);
        Assert.Equal("nový z NAS", System.IO.File.ReadAllText(_fx.ServerFile(@"Nová\nový.pdf")));
        Assert.Empty(Directory.GetFileSystemEntries(_fx.Ws.Pc));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderDeletedOnPc_OnNas, Folder, 1), _fx.Messages);
    }

    private sealed class SyncProgress(Action<OperationProgress> report) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => report(value);
    }
}
