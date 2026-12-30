// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Diagnostics;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Upload to company (docs/rozbor_m3.md, 2.2, 4 and 5; reference: ServerSyncServiceTests – upload): both writes to the
/// server, the backups, Current, the baseline, a colleague who opens or saves the file after the confirmation, an error
/// in every step before the rename (the file on the server stays byte for byte as it was) and the target held open.
/// All in a TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class UploadTests : IDisposable
{
    private const string Name = "Seznam.ods";

    private readonly OperationFixture _fx = new(Name, "Stav.ods");

    public UploadTests()
    {
        // As after a download two days ago; the working copy of Seznam.ods is edited today.
        File.SetLastWriteTimeUtc(_fx.ServerFile(Name), ServerSaved);
        _fx.Downloaded(Name);
        _fx.Downloaded("Stav.ods");
        TempWorkspace.WriteFile(Working, "verze 2 z PC", Edited);
    }

    private static DateTime ServerSaved { get; } = new DateTime(2026, 11, 28, 13, 20, 0, DateTimeKind.Utc);

    private static DateTime Edited { get; } = DateTime.UtcNow.AddMinutes(-10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Server => _fx.ServerFile(Name);

    private string Working => _fx.WorkingFile(Name);

    private string Current => _fx.CurrentFile(Name);

    private string ServerBackup => Path.Combine(_fx.ServerBackupFolder, BackupName.For(Name, ServerSaved));

    public void Dispose() => _fx.Dispose();

    private async Task<UploadCandidate?> PrepareAsync(string name = Name)
    {
        var plan = await _fx.Service().PrepareUploadAsync(_fx.Items, _fx.State, cancellationToken: Token);
        return plan.Items.SingleOrDefault(item => item.Item.FileName == name);
    }

    // ------------------------------------------------------------------ The window (table 2.2)

    [Fact]
    public async Task Prepare_ModifiedWorkingCopy_ShowsBothWritesToTheServer()
    {
        var candidate = await PrepareAsync();

        Assert.NotNull(candidate);
        Assert.True(candidate.CanUpload);
        Assert.False(candidate.IsNewOnServer);
        Assert.Equal(ServerBackup, candidate.ServerBackupPath);
        Assert.Equal(TextFormat.Format(Strings.Upload_Item_ServerBackup, ServerBackup), candidate.Lines[0]);
        Assert.StartsWith(Strings.Upload_Item_NewVersion[..3], candidate.Lines[1], StringComparison.Ordinal);
        Assert.EndsWith(Server, candidate.Lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Prepare_SameBackupOnTheServer_SaysSo()
    {
        TempWorkspace.WriteFile(ServerBackup, File.ReadAllText(Server), ServerSaved);

        var candidate = await PrepareAsync();

        Assert.True(candidate!.ServerBackupExists);
        Assert.Equal(TextFormat.Format(Strings.Upload_Item_ServerBackupExists, ServerBackup), candidate.Lines[0]);
    }

    [Fact]
    public async Task Prepare_UnchangedFiles_AreNotOffered()
    {
        Assert.Null(await PrepareAsync("Stav.ods"));
    }

    [Fact]
    public async Task Prepare_ChangedOnServer_IsBlocked()
    {
        TempWorkspace.WriteFile(Server, "zápisy kolegů", DateTime.UtcNow.AddMinutes(-5));

        var candidate = await PrepareAsync();

        Assert.False(candidate!.CanUpload);
        Assert.StartsWith(Strings.Upload_Blocked_ChangedOnServer[..10], candidate.Blocked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Prepare_OpenedByAColleague_IsBlocked()
    {
        TempWorkspace.CreateLibreOfficeLock(Server, "Kája Novák", "PC-SKLEP");

        var candidate = await PrepareAsync();

        Assert.False(candidate!.CanUpload);
        Assert.Contains("Kája Novák", candidate.Blocked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Prepare_OpenWorkingCopy_IsBlocked()
    {
        TempWorkspace.CreateOfficeOwnerFile(Working, "Kája");

        var candidate = await PrepareAsync();

        Assert.False(candidate!.CanUpload);
        Assert.StartsWith(Strings.Upload_Blocked_WorkingLocked[..15], candidate.Blocked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Prepare_ContentOfTheServerNotTheBaseline_IsBlocked()
    {
        var length = new FileInfo(Server).Length;
        File.WriteAllText(Server, new string('x', (int)length));
        File.SetLastWriteTimeUtc(Server, ServerSaved);

        var candidate = await PrepareAsync();

        Assert.Equal(Strings.Upload_Blocked_ContentNotBase, candidate!.Blocked);
    }

    [Fact]
    public async Task Prepare_NotDownloaded_IsBlocked_OrNotOfferedWithTheSameContent()
    {
        _fx.State.Files.Clear();

        Assert.Equal(Strings.Upload_Blocked_NotDownloaded, (await PrepareAsync())!.Blocked);
        Assert.Null(await PrepareAsync("Stav.ods"));
    }

    [Fact]
    public async Task Prepare_NewFile_IsCreatedOnTheServer()
    {
        File.Delete(_fx.ServerFile("Stav.ods"));
        _fx.State.Files.Remove(_fx.File("Stav.ods").Id);

        var candidate = await PrepareAsync("Stav.ods");

        Assert.True(candidate!.CanUpload);
        Assert.True(candidate.IsNewOnServer);
        Assert.Null(candidate.ServerBackupPath);
        Assert.StartsWith(Strings.Upload_Item_NewFile[..5], candidate.Lines[0], StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ The upload (4.1)

    [Fact]
    public async Task Upload_ReplacesTheFile_SavesThePreviousVersionOnTheServer_AndUpdatesEverything()
    {
        var previous = File.ReadAllText(Server);

        var summary = await _fx.UploadAsync(null, Name);

        Assert.Equal(1, summary.Done);
        Assert.Equal("verze 2 z PC", File.ReadAllText(Server));
        Assert.Equal(Edited, File.GetLastWriteTimeUtc(Server));
        Assert.Equal(previous, File.ReadAllText(ServerBackup));
        Assert.Equal(ServerSaved, File.GetLastWriteTimeUtc(ServerBackup));
        Assert.Equal("verze 2 z PC", File.ReadAllText(Path.Combine(_fx.BackupFolder, BackupName.For(Name, Edited))));
        Assert.Equal("verze 2 z PC", File.ReadAllText(Current));

        var record = _fx.State.Find(_fx.File(Name).Id)!;
        Assert.Equal(new FileInfo(Server).Length, record.ServerLength);
        Assert.Equal(Edited, record.ServerLastWriteUtc);
        Assert.Equal(FileOps.ComputeHash(Working), record.BaseHash);
        Assert.Equal(Edited, record.PcLastWriteUtc);
        Assert.Equal(File.GetLastWriteTimeUtc(Current), record.CurrentLastWriteUtc);
        Assert.NotNull(record.LastUploadUtc);
        Assert.Equal(ServerBackup, record.LastArchivePath);
        Assert.Equal(2, _fx.Saves);

        Assert.Contains(TextFormat.Format(Strings.Log_FolderCreated, _fx.ServerBackupFolder), _fx.Messages);
        Assert.Contains(TextFormat.Format(Strings.Log_ServerBackupSaved, "Seznam", Path.GetFileName(ServerBackup), _fx.ServerBackupFolder), _fx.Messages);
        Assert.Contains(TextFormat.Format(Strings.Log_Uploaded, "Seznam", Server), _fx.Messages);
        Assert.Contains(TextFormat.Format(Strings.Log_CurrentUpdated, "Seznam", Current), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());

        var check = await _fx.Service().CheckAsync(_fx.Items, _fx.State, cancellationToken: Token);
        Assert.Equal(FileState.Ok, check.Results.Single(r => r.File.FileName == Name).State);
    }

    [Fact]
    public async Task Upload_SameBackupOnTheServer_IsNotCopied_OtherOneGetsNumber()
    {
        TempWorkspace.WriteFile(ServerBackup, File.ReadAllText(Server), ServerSaved);
        await _fx.UploadAsync(null, Name);
        Assert.Single(OperationFixture.FilesIn(_fx.ServerBackupFolder));

        // Next round: the backup name of the uploaded version is taken by another content.
        TempWorkspace.WriteFile(Working, "verze 3 z PC", DateTime.UtcNow.AddMinutes(-1));
        var taken = Path.Combine(_fx.ServerBackupFolder, BackupName.For(Name, Edited));
        TempWorkspace.WriteFile(taken, "jiný obsah", Edited);
        await _fx.UploadAsync(null, Name);

        Assert.Equal("verze 2 z PC", File.ReadAllText(Path.Combine(_fx.ServerBackupFolder, BackupName.WithNumber(BackupName.For(Name, Edited), 2))));
        Assert.Equal("jiný obsah", File.ReadAllText(taken));
        Assert.Equal("verze 3 z PC", File.ReadAllText(Server));
    }

    [Fact]
    public async Task Upload_NewFile_IsCreated_WithoutABackupOnTheServer()
    {
        File.Delete(_fx.ServerFile("Stav.ods"));
        _fx.State.Files.Remove(_fx.File("Stav.ods").Id);
        TempWorkspace.WriteFile(_fx.WorkingFile("Stav.ods"), "nový štítek", Edited);

        var summary = await _fx.UploadAsync(null, "Stav.ods");

        Assert.Equal(1, summary.Done);
        Assert.Equal("nový štítek", File.ReadAllText(_fx.ServerFile("Stav.ods")));
        Assert.False(Directory.Exists(_fx.ServerBackupFolder));
        Assert.True(_fx.State.Find(_fx.File("Stav.ods").Id)!.HasBase);
        Assert.Contains(TextFormat.Format(Strings.Log_UploadedNew, "Stav", _fx.ServerFile("Stav.ods")), _fx.Messages);
    }

    [Fact]
    public async Task Upload_NewFileCreatedByAColleagueMeanwhile_IsNotOverwritten()
    {
        File.Delete(_fx.ServerFile("Stav.ods"));
        _fx.State.Files.Remove(_fx.File("Stav.ods").Id);
        TempWorkspace.WriteFile(_fx.WorkingFile("Stav.ods"), "nový štítek", Edited);
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.UploadRename && path.EndsWith("Stav.ods", StringComparison.Ordinal))
                TempWorkspace.WriteFile(_fx.ServerFile("Stav.ods"), "kolegův soubor");
        };

        var summary = await _fx.UploadAsync(null, "Stav.ods");

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("kolegův soubor", File.ReadAllText(_fx.ServerFile("Stav.ods")));
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_ColleagueOpensTheFileAfterTheConfirmation_IsNotWritten()
    {
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.UploadFinalCheck)
                TempWorkspace.CreateLibreOfficeLock(Server, "Kája Novák", "PC-SKLEP");
        };

        var summary = await _fx.UploadAsync(null, Name);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("obsah Seznam.ods", File.ReadAllText(Server));
        Assert.Equal(ServerSaved, File.GetLastWriteTimeUtc(Server));
        // Right before the write the content of a lock is not read: the check did not see this one, so the user is unknown.
        Assert.Contains(_fx.Messages, message => message.Contains(Strings.Lock_UnknownUser, StringComparison.Ordinal));
        Assert.DoesNotContain(_fx.Messages, message => message.Contains("Kája Novák", StringComparison.Ordinal));
        Assert.Empty(_fx.TempFilesLeft());
        Assert.True(File.Exists(ServerBackup));
    }

    [Fact]
    public async Task Upload_ColleagueSavesTheFileAfterTheConfirmation_IsNotWritten()
    {
        var saved = DateTime.UtcNow.AddMinutes(-1);
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.UploadFinalCheck)
                TempWorkspace.WriteFile(Server, "kolega uložil", saved);
        };

        var summary = await _fx.UploadAsync(null, Name);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("kolega uložil", File.ReadAllText(Server));
        Assert.Contains(_fx.Messages, message => message.StartsWith(TextFormat.Format(Strings.Log_Upload_Skipped, "Seznam", string.Empty), StringComparison.Ordinal));
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_ServerChangedBeforeTheBackups_IsNotWritten_AndNothingIsBackedUp()
    {
        var service = _fx.Service();
        var plan = await service.PrepareUploadAsync(_fx.Items, _fx.State, cancellationToken: Token);
        TempWorkspace.WriteFile(Server, "zápisy kolegů", DateTime.UtcNow.AddMinutes(-1));

        var summary = await service.ExecuteUploadAsync(plan.Items.Where(c => c.CanUpload).ToList(), plan.PreparedAtUtc, _fx.State, _fx.Settings, _fx.Drives, _fx.Log, _fx.SaveState, cancellationToken: Token);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("zápisy kolegů", File.ReadAllText(Server));
        Assert.False(Directory.Exists(_fx.ServerBackupFolder));
    }

    public static TheoryData<OperationPoint> StepsBeforeTheRename => new()
    {
        OperationPoint.UploadSnapshot,
        OperationPoint.UploadRecheck,
        OperationPoint.UploadBackupWorking,
        OperationPoint.UploadServerBackup,
        OperationPoint.FolderCreate,
        OperationPoint.TempWritten,
        OperationPoint.UploadServerBackupRename,
        OperationPoint.UploadNewVersion,
        OperationPoint.UploadFinalCheck,
        OperationPoint.UploadRename,
    };

    [Theory]
    [MemberData(nameof(StepsBeforeTheRename))]
    public async Task Upload_ErrorInAStepBeforeTheRename_LeavesTheFileOnTheServerAsItWas(OperationPoint failing)
    {
        var file = Describe(Server);
        var occurrences = 0;
        _fx.OnPoint = (point, _) =>
        {
            if (point == failing && occurrences++ == 0)
                throw new IOException("The network name is no longer available.");
        };

        var summary = await _fx.UploadAsync(null, Name);

        Assert.Equal(1, summary.Failed);
        Assert.Equal(file, Describe(Server));
        Assert.Empty(_fx.TempFilesLeft());
        Assert.Contains(TextFormat.Format(Strings.Log_Upload_Failed, "Seznam", "The network name is no longer available."), _fx.Messages);
        Assert.False(_fx.State.Find(_fx.File(Name).Id)!.LastUploadUtc.HasValue);
        // Nothing in the Backup on the server is ever deleted: at most the backup is there.
        Assert.True(OperationFixture.FilesIn(_fx.ServerBackupFolder).Count <= 1);
    }

    [Fact]
    public async Task Upload_CopyOnTheServerDoesNotMatch_IsCancelled()
    {
        var file = Describe(Server);
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.TempWritten && Path.GetFileName(path).StartsWith(Name + ".sf-", StringComparison.Ordinal) && Path.GetDirectoryName(path) == _fx.Group.ServerRoot
                && _fx.Points.Count(p => p.Point == OperationPoint.UploadNewVersion) == 1)
                File.AppendAllText(path, "porucha");
        };

        var summary = await _fx.UploadAsync(null, Name);

        Assert.Equal(1, summary.Failed);
        Assert.Equal(file, Describe(Server));
        Assert.Contains(TextFormat.Format(Strings.Log_Upload_HashMismatch, "Seznam"), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_TargetHeldOpenByAnotherProgram_TriesThreeTimes_AndKeepsTheFile()
    {
        var file = Describe(Server);
        FileStream? holder = null;
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.UploadRename)
                holder ??= new FileStream(Server, FileMode.Open, FileAccess.Read, FileShare.Read);
        };

        try
        {
            var summary = await _fx.UploadAsync(null, Name);
            Assert.Equal(1, summary.Failed);
        }
        finally
        {
            holder?.Dispose();
        }

        Assert.Equal(3, _fx.Points.Count(p => p.Point == OperationPoint.UploadRename));
        Assert.Equal(3, _fx.Points.Count(p => p.Point == OperationPoint.UploadFinalCheck));
        Assert.Equal(file, Describe(Server));
        Assert.Contains(TextFormat.Format(Strings.Log_Upload_Failed, "Seznam", Strings.Reason_TargetInUse), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Upload_TargetReleasedAfterTheFirstAttempt_IsUploaded()
    {
        FileStream? holder = null;
        _fx.OnPoint = (point, _) =>
        {
            if (point != OperationPoint.UploadRename)
                return;
            if (holder is null)
                holder = new FileStream(Server, FileMode.Open, FileAccess.Read, FileShare.Read);
            else
                holder.Dispose();
        };

        var summary = await _fx.UploadAsync(null, Name);

        Assert.Equal(1, summary.Done);
        Assert.Equal("verze 2 z PC", File.ReadAllText(Server));
    }

    [Fact]
    public async Task Upload_MainFolderMissing_CreatesNothing()
    {
        var service = _fx.Service();
        var plan = await service.PrepareUploadAsync(_fx.Items, _fx.State, cancellationToken: Token);
        Directory.Delete(_fx.Group.ServerRoot, recursive: true);

        var summary = await service.ExecuteUploadAsync(plan.Items.Where(c => c.CanUpload).ToList(), plan.PreparedAtUtc, _fx.State, _fx.Settings, _fx.Drives, _fx.Log, _fx.SaveState, cancellationToken: Token);

        Assert.Equal(1, summary.Skipped);
        Assert.False(Directory.Exists(_fx.Group.ServerRoot));
    }

    [Fact]
    public async Task Upload_WorkingCopySavedDuringTheUpload_EverythingGetsTheSnapshot()
    {
        var snapshot = File.ReadAllText(Working);
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.UploadRecheck)
                TempWorkspace.WriteFile(Working, "uloženo během nahrávání", DateTime.UtcNow);
        };

        await _fx.UploadAsync(null, Name);

        Assert.Equal(snapshot, File.ReadAllText(Server));
        Assert.Equal(snapshot, File.ReadAllText(Current));
        Assert.Equal(snapshot, File.ReadAllText(Path.Combine(_fx.BackupFolder, BackupName.For(Name, Edited))));
        Assert.Equal("uloženo během nahrávání", File.ReadAllText(Working));

        var check = await _fx.Service().CheckAsync(_fx.Items, _fx.State, cancellationToken: Token);
        Assert.Equal(FileState.ModifiedOnPc, check.Results.Single(r => r.File.FileName == Name).State);
    }

    [Fact]
    public async Task Upload_WorkingCopyOpenedAfterTheWindow_IsSkipped()
    {
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.UploadSnapshot)
                TempWorkspace.CreateLibreOfficeLock(Working, "Kája", "PC-DOMA");
        };
        var file = Describe(Server);

        var summary = await _fx.UploadAsync(null, Name);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(file, Describe(Server));
    }

    [Fact]
    public async Task Upload_OpenCurrent_IsNotOverwritten_TheUploadCounts()
    {
        TempWorkspace.CreateLibreOfficeLock(Current, "Kája", "PC-DOMA");
        var current = File.ReadAllText(Current);

        var summary = await _fx.UploadAsync(null, Name);

        Assert.Equal(1, summary.Done);
        Assert.Equal("verze 2 z PC", File.ReadAllText(Server));
        Assert.Equal(current, File.ReadAllText(Current));
        Assert.Null(_fx.State.Find(_fx.File(Name).Id)!.CurrentLastWriteUtc);
        Assert.Contains(_fx.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.StartsWith(TextFormat.Format(Strings.Log_CurrentNotUpdated, "Seznam", "Current", string.Empty), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Upload_OpenCurrent_WhoComesFromTheCheck_TheLockIsNotRead()
    {
        var lockPath = TempWorkspace.CreateLibreOfficeLock(Current, "Kája", "PC-DOMA");
        FileStream? alone = null;
        _fx.OnPoint = (point, _) =>
        {
            // From here on nobody can read the content of the lock.
            if (point == OperationPoint.UploadCurrent)
                alone ??= new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        };

        try
        {
            var summary = await _fx.UploadAsync(null, Name);

            Assert.Equal(1, summary.Done);
            Assert.Contains(_fx.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("PC-DOMA", StringComparison.Ordinal));
        }
        finally
        {
            alone?.Dispose();
        }
    }

    [Fact]
    public async Task Upload_CurrentOpenedAfterTheWindow_IsNotOverwritten_TheUserIsUnknown()
    {
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.UploadCurrent)
                TempWorkspace.CreateLibreOfficeLock(Current, "Kája", "PC-DOMA");
        };
        var current = File.ReadAllText(Current);

        var summary = await _fx.UploadAsync(null, Name);

        Assert.Equal(1, summary.Done);
        Assert.Equal(current, File.ReadAllText(Current));
        var warning = Assert.Single(_fx.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains(Strings.Lock_UnknownUser, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("PC-DOMA", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Upload_ChangedCurrent_IsSavedToBackupFirst()
    {
        var edited = DateTime.UtcNow.AddHours(-2);
        TempWorkspace.WriteFile(Current, "omylem upraveno", edited);

        await _fx.UploadAsync(null, Name);

        Assert.Equal("omylem upraveno", File.ReadAllText(Path.Combine(_fx.BackupFolder, BackupName.For(Name, edited))));
        Assert.Equal("verze 2 z PC", File.ReadAllText(Current));
    }

    [Fact]
    public async Task Upload_WaitsForTheGapAfterTheListing()
    {
        var phases = new List<OperationPhase>();
        var service = _fx.Service(finalCheckGap: TimeSpan.FromMilliseconds(700));
        var plan = await service.PrepareUploadAsync(_fx.Items, _fx.State, cancellationToken: Token);
        var watch = Stopwatch.StartNew();
        TimeSpan? checkedAt = null;
        _fx.OnPoint = (point, _) => checkedAt ??= point == OperationPoint.UploadFinalCheck ? watch.Elapsed : null;

        await service.ExecuteUploadAsync(plan.Items.Where(c => c.CanUpload).ToList(), plan.PreparedAtUtc, _fx.State, _fx.Settings, _fx.Drives, _fx.Log, _fx.SaveState,
            new SyncProgress(progress => phases.Add(progress.Phase)), Token);

        Assert.NotNull(checkedAt);
        Assert.True(DateTime.UtcNow - plan.PreparedAtUtc >= TimeSpan.FromMilliseconds(700));
        Assert.Contains(OperationPhase.FinalCheck, phases);
    }

    [Fact]
    public async Task Upload_FreshReadsDecide_NotTheChecksOfTheWindow()
    {
        var fresh = new CountingFreshReader();
        await _fx.UploadAsync(_fx.Service(fresh), Name);

        Assert.Contains(Server, fresh.Locks);
        Assert.Contains(Server, fresh.Facts);
    }

    [Fact]
    public async Task Upload_WorkingFoldersOnAServerNow_WritesNothing()
    {
        _fx.Settings.WorkingFoldersOnNas = true;
        var service = _fx.Service();
        var plan = await service.PrepareUploadAsync(_fx.Items, _fx.State, cancellationToken: Token);
        var everything = _fx.Ws.DetailedSnapshot(_fx.Ws.Server, _fx.Ws.Pc);
        _fx.Group.ServerRoot = @"\\server\firma\UKÁZKA 1";
        _fx.Group.PcRoot = @"U:\UKÁZKA 1";
        _fx.Drives.Network("U", @"\\server\firma");

        var summary = await service.ExecuteUploadAsync(plan.Items.Where(c => c.CanUpload).ToList(), plan.PreparedAtUtc, _fx.State, _fx.Settings, _fx.Drives, _fx.Log, _fx.SaveState, cancellationToken: Token);

        Assert.True(summary.NotStarted);
        Assert.Equal(everything, _fx.Ws.DetailedSnapshot(_fx.Ws.Server, _fx.Ws.Pc));
    }

    /// <summary>The same as in the download (docs/bezpecnost.md, finding 9): nothing gets to the server either.</summary>
    [Fact]
    public async Task Upload_WithSettingsTheWindowWouldRefuse_WritesNothing()
    {
        _fx.UseNameOfWorkingForBackup();
        var everything = _fx.Ws.DetailedSnapshot(_fx.Ws.Server, _fx.Ws.Pc);

        var summary = await _fx.UploadAsync(null, Name);

        Assert.True(summary.NotStarted);
        Assert.Equal(everything, _fx.Ws.DetailedSnapshot(_fx.Ws.Server, _fx.Ws.Pc));
        Assert.Contains(_fx.Entries, entry => entry.Level == LogLevel.Error && entry.Message == TextFormat.Format(Strings.Log_OperationNotStarted, OperationFixture.SameNamesError));
    }

    private static string Describe(string path)
    {
        var file = new FileInfo(path);
        return $"{file.Length} {file.LastWriteTimeUtc:O} {FileOps.ComputeHash(path)}";
    }

    private sealed class SyncProgress(Action<OperationProgress> report) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => report(value);
    }

    /// <summary>The real fresh reads, recorded.</summary>
    private sealed class CountingFreshReader : IFreshReader
    {
        private readonly FileSystemFreshReader _disk = new();

        public System.Collections.Concurrent.ConcurrentBag<string> Facts { get; } = [];

        public System.Collections.Concurrent.ConcurrentBag<string> Locks { get; } = [];

        public FileFacts ReadFacts(string path)
        {
            Facts.Add(path);
            return _disk.ReadFacts(path);
        }

        public FoundLock? FindLock(string filePath)
        {
            Locks.Add(filePath);
            return _disk.FindLock(filePath);
        }

        public FileAttributes? ReadFolderAttributes(string folder) => _disk.ReadFolderAttributes(folder);

        public int? ReadInternetZone(string path) => _disk.ReadInternetZone(path);
    }
}
