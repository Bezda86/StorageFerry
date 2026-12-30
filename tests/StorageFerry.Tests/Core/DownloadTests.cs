// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Download from company (docs/rozbor_m3.md, 2.1 and 3; reference: ServerSyncServiceTests – download): the default
/// choice, the backups, Current and Working, the baseline, an error in every step and that the server is only read.
/// All in a TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class DownloadTests : IDisposable
{
    private const string Name = "Seznam.ods";

    private readonly OperationFixture _fx = new(Name, "Stav.ods");

    public void Dispose() => _fx.Dispose();

    private string Server => _fx.ServerFile(Name);

    private string Working => _fx.WorkingFile(Name);

    private string Current => _fx.CurrentFile(Name);

    private async Task<DownloadPlanItem> PlanAsync(string name = Name)
    {
        var plan = await _fx.Service().PlanDownloadAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);
        return plan.Items.Single(item => item.Item.FileName == name);
    }

    // ------------------------------------------------------------------ Default choice (table 2.1)

    [Fact]
    public async Task Plan_ChangedOnServer_IsChecked()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega doplnil", DateTime.UtcNow.AddMinutes(-5));

        var item = await PlanAsync();

        Assert.Equal(FileState.ChangedOnServer, item.Check.State);
        Assert.True(item.CanDownload);
        Assert.True(item.SelectedByDefault);
        Assert.False(item.OverwritesChanges);
    }

    [Fact]
    public async Task Plan_NotDownloadedWithoutWorkingCopy_IsChecked()
    {
        var item = await PlanAsync();

        Assert.Equal(FileState.NotDownloaded, item.Check.State);
        Assert.True(item.SelectedByDefault);
        Assert.Null(item.Warning);
    }

    [Fact]
    public async Task Plan_WorkingCopyWithTheSameContent_IsCheckedWithoutQuestion()
    {
        TempWorkspace.WriteFile(Working, File.ReadAllText(Server), DateTime.UtcNow.AddDays(-3));

        var item = await PlanAsync();

        Assert.True(item.SelectedByDefault);
        Assert.True(item.WorkingSameAsServer);
        Assert.False(item.OverwritesChanges);
        Assert.Contains(Strings.Download_Item_SameAsServer, item.Lines);
    }

    [Fact]
    public async Task Plan_WorkingCopyNotDownloadedAndDifferent_NeedsTheQuestion()
    {
        var saved = new DateTime(2026, 11, 27, 9, 30, 0, DateTimeKind.Utc);
        TempWorkspace.WriteFile(Working, "ruční kopie", saved);

        var item = await PlanAsync();

        Assert.False(item.SelectedByDefault);
        Assert.True(item.OverwritesChanges);
        Assert.Equal(TextFormat.Format(Strings.Download_Item_NotDownloadedDiffers, "Backup", BackupName.For(Name, saved)), item.Warning);
    }

    [Fact]
    public async Task Plan_ModifiedWorkingCopy_IsNotChecked_AndWarns()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Working, "rozpracováno", DateTime.UtcNow);

        var item = await PlanAsync();

        Assert.Equal(FileState.ModifiedOnPc, item.Check.State);
        Assert.False(item.SelectedByDefault);
        Assert.True(item.OverwritesChanges);
        Assert.StartsWith(Strings.Download_Item_OverwritesChanges[..20], item.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_Conflict_IsNotChecked()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Working, "rozpracováno", DateTime.UtcNow);
        TempWorkspace.WriteFile(Server, "kolega", DateTime.UtcNow.AddMinutes(-5));

        var item = await PlanAsync();

        Assert.Equal(FileState.Conflict, item.Check.State);
        Assert.False(item.SelectedByDefault);
        Assert.True(item.OverwritesChanges);
    }

    [Fact]
    public async Task Plan_Unchanged_IsNotChecked_NothingNew()
    {
        _fx.Downloaded(Name);

        var item = await PlanAsync();

        Assert.Equal(FileState.Ok, item.Check.State);
        Assert.False(item.SelectedByDefault);
        Assert.True(item.CanDownload);
        Assert.Contains(Strings.Download_Item_NothingNew, item.Lines);
    }

    [Fact]
    public async Task Plan_MissingWorkingCopy_IsChecked()
    {
        _fx.Downloaded(Name);
        File.Delete(Working);

        var item = await PlanAsync();

        Assert.Equal(FileState.PcFileMissing, item.Check.State);
        Assert.True(item.SelectedByDefault);
    }

    [Fact]
    public async Task Plan_OpenOnTheServer_IsDownloadable_WithTheLastSavedVersion()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega uložil", DateTime.UtcNow.AddMinutes(-5));
        TempWorkspace.CreateLibreOfficeLock(Server, "Jana Dvořáková", "PC-SKLEP");

        var item = await PlanAsync();

        Assert.Equal(FileState.Locked, item.Check.State);
        Assert.True(item.SelectedByDefault);
        Assert.Contains(item.Lines, line => line.Contains("Jana Dvořáková", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Plan_OpenWorkingCopy_AndOpenCurrent_AreBlocked()
    {
        _fx.Downloaded(Name);
        _fx.Downloaded("Stav.ods");
        TempWorkspace.CreateLibreOfficeLock(Working, "Kája", "PC-DOMA");
        TempWorkspace.CreateLibreOfficeLock(_fx.CurrentFile("Stav.ods"), "Kája", "PC-DOMA");

        var working = await PlanAsync();
        var current = await PlanAsync("Stav.ods");

        Assert.False(working.CanDownload);
        Assert.StartsWith(Strings.Download_Blocked_WorkingLocked[..15], working.Blocked, StringComparison.Ordinal);
        Assert.False(current.CanDownload);
        Assert.Contains("Current", current.Blocked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_NewOrMissingOnServer_IsBlocked()
    {
        File.Delete(Server);
        TempWorkspace.WriteFile(Working, "jen v pracovní kopii");

        var item = await PlanAsync();

        Assert.Equal(FileState.NewOnPc, item.Check.State);
        Assert.False(item.CanDownload);
        Assert.Equal(item.Check.Detail, item.Blocked);
    }

    // ------------------------------------------------------------------ The download (section 3)

    [Fact]
    public async Task Download_WritesBackupCurrentAndWorking_WithTheTimeOfTheServer_AndRecordsTheBaseline()
    {
        var saved = new DateTime(2026, 11, 28, 13, 20, 0, DateTimeKind.Utc);
        TempWorkspace.WriteFile(Server, "verze ze serveru", saved);

        var summary = await _fx.DownloadAsync(null, Name);

        Assert.Equal(1, summary.Done);
        foreach (var copy in new[] { Working, Current })
        {
            Assert.Equal("verze ze serveru", File.ReadAllText(copy));
            Assert.Equal(saved, File.GetLastWriteTimeUtc(copy));
        }

        var backup = Path.Combine(_fx.BackupFolder, BackupName.For(Name, saved));
        Assert.Equal("verze ze serveru", File.ReadAllText(backup));
        Assert.Equal(saved, File.GetLastWriteTimeUtc(backup));

        var record = _fx.State.Find(_fx.File(Name).Id)!;
        Assert.True(record.HasBase);
        Assert.Equal(saved, record.ServerLastWriteUtc);
        Assert.Equal(FileOps.ComputeHash(Server), record.BaseHash);
        Assert.Equal(saved, record.PcLastWriteUtc);
        Assert.Equal(saved, record.CurrentLastWriteUtc);
        Assert.Equal(new FileInfo(Current).Length, record.CurrentLength);
        Assert.NotNull(record.LastDownloadUtc);
        Assert.Equal(backup, record.LastArchivePath);
        Assert.Equal(1, _fx.Saves);
        Assert.Contains(TextFormat.Format(Strings.Log_Downloaded, "Seznam", Current, Working), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());

        var check = await _fx.Service().CheckAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(FileState.Ok, check.Results.Single(r => r.File.FileName == Name).State);
    }

    [Fact]
    public async Task Download_NeverWritesToTheServer()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega doplnil", DateTime.UtcNow.AddMinutes(-5));
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Server);

        await _fx.DownloadAsync(null, Name, "Stav.ods");

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Server));
    }

    [Fact]
    public async Task Download_SameBackupIsNotCopiedTwice()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega doplnil", DateTime.UtcNow.AddMinutes(-5));
        await _fx.DownloadAsync(null, Name);
        File.Delete(Working);

        await _fx.DownloadAsync(null, Name);

        Assert.Single(OperationFixture.FilesIn(_fx.BackupFolder));
        Assert.Contains(_fx.Messages, message => message.StartsWith(TextFormat.Format(Strings.Log_BackupAlreadyThere, "Seznam", string.Empty), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Download_VersionOfAnOlderYear_GoesToTheArchive()
    {
        var lastYear = DateTime.UtcNow.Year - 1;
        var saved = new DateTime(lastYear, 12, 30, 10, 0, 0, DateTimeKind.Utc);
        TempWorkspace.WriteFile(Server, "loňská verze", saved);
        TempWorkspace.WriteFile(Path.Combine(_fx.BackupFolder, $"Stav {DateTime.UtcNow.Year}-01-02-08-00.ods"), "letošní záloha", DateTime.UtcNow);

        await _fx.DownloadAsync(null, Name);

        var archived = Path.Combine(_fx.ArchiveFolder, lastYear.ToString(System.Globalization.CultureInfo.InvariantCulture), BackupName.For(Name, saved));
        Assert.Equal("loňská verze", File.ReadAllText(archived));
        Assert.Equal(archived, _fx.State.Find(_fx.File(Name).Id)!.LastArchivePath);
    }

    [Fact]
    public async Task Download_ConfirmedOverwrite_SavesTheWorkingCopyFirst()
    {
        _fx.Downloaded(Name);
        var edited = new DateTime(2026, 11, 30, 15, 12, 0, DateTimeKind.Utc);
        TempWorkspace.WriteFile(Working, "rozpracováno", edited);
        TempWorkspace.WriteFile(Server, "kolega", DateTime.UtcNow.AddMinutes(-5));

        var summary = await _fx.DownloadAsync(null, Name);

        Assert.Equal(1, summary.Done);
        Assert.Equal("kolega", File.ReadAllText(Working));
        var backup = Path.Combine(_fx.BackupFolder, BackupName.For(Name, edited));
        Assert.Equal("rozpracováno", File.ReadAllText(backup));
        Assert.Contains(TextFormat.Format(Strings.Log_WorkingBackedUp, "Seznam", Path.GetFileName(backup), _fx.BackupFolder), _fx.Messages);
    }

    [Fact]
    public async Task Download_WorkingCopyWithTheSameContent_IsNotBackedUp()
    {
        TempWorkspace.WriteFile(Working, File.ReadAllText(Server), DateTime.UtcNow.AddDays(-3));

        await _fx.DownloadAsync(null, Name);

        Assert.Single(OperationFixture.FilesIn(_fx.BackupFolder));
        Assert.True(_fx.State.Find(_fx.File(Name).Id)!.HasBase);
    }

    [Fact]
    public async Task Download_ChangedCurrent_IsSavedToBackupWithoutQuestion()
    {
        _fx.Downloaded(Name);
        var edited = new DateTime(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);
        TempWorkspace.WriteFile(Current, "omylem upraveno", edited);
        TempWorkspace.WriteFile(Server, "kolega", DateTime.UtcNow.AddMinutes(-5));

        var plan = await PlanAsync();
        Assert.Contains(TextFormat.Format(Strings.Download_Item_CurrentBackup, "Current", "Backup"), plan.Lines);

        await _fx.DownloadAsync(null, Name);

        Assert.Equal("omylem upraveno", File.ReadAllText(Path.Combine(_fx.BackupFolder, BackupName.For(Name, edited))));
        Assert.Equal("kolega", File.ReadAllText(Current));
        Assert.Contains(TextFormat.Format(Strings.Log_CurrentBackedUp, "Seznam", "Current", BackupName.For(Name, edited), _fx.BackupFolder), _fx.Messages);
    }

    [Fact]
    public async Task Download_OpenOnTheServer_LogsTheLock()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega uložil", DateTime.UtcNow.AddMinutes(-5));
        TempWorkspace.CreateLibreOfficeLock(Server, "Jana Dvořáková", "PC-SKLEP");

        await _fx.DownloadAsync(null, Name);

        Assert.Equal("kolega uložil", File.ReadAllText(Working));
        Assert.Contains(_fx.Messages, message => message.Contains("Jana Dvořáková", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Download_WorkingCopyOpenedAfterTheWindow_IsSkipped()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega", DateTime.UtcNow.AddMinutes(-5));
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.DownloadRecheck)
                TempWorkspace.CreateLibreOfficeLock(Working, "Kája", Environment.MachineName);
        };
        var before = File.ReadAllText(Working);

        var summary = await _fx.DownloadAsync(null, Name);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(before, File.ReadAllText(Working));
    }

    [Fact]
    public async Task Download_WorkingCopyEditedAfterTheWindow_IsNotOverwrittenWithoutQuestion()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega", DateTime.UtcNow.AddMinutes(-5));
        var service = _fx.Service();
        var plan = await service.PlanDownloadAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);
        TempWorkspace.WriteFile(Working, "uloženo po otevření okna", DateTime.UtcNow);

        var summary = await service.ExecuteDownloadAsync(plan.Items.Where(i => i.Item.FileName == Name).ToList(), _fx.State, _fx.Settings, _fx.Drives, _fx.Log, _fx.SaveState, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("uloženo po otevření okna", File.ReadAllText(Working));
        Assert.Contains(TextFormat.Format(Strings.Log_Download_Skipped, "Seznam", Strings.Reason_WorkingChangedMeanwhile), _fx.Messages);
    }

    [Fact]
    public async Task Download_ServerChangesWhileReading_WritesNothing()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega", DateTime.UtcNow.AddMinutes(-5));
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.DownloadServerRead)
                TempWorkspace.WriteFile(Server, "kolega znovu uložil", DateTime.UtcNow);
        };
        var before = _fx.Ws.DetailedSnapshot(_fx.Group.PcRoot);

        var summary = await _fx.DownloadAsync(null, Name);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Group.PcRoot));
        Assert.Contains(TextFormat.Format(Strings.Log_Download_Skipped, "Seznam", Strings.Reason_ChangedWhileReading), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    public static TheoryData<OperationPoint> StepsBeforeWorking => new()
    {
        OperationPoint.DownloadBackupWorking,
        OperationPoint.DownloadBackupCurrent,
        OperationPoint.DownloadBackupServerVersion,
        OperationPoint.DownloadReplaceCurrent,
        OperationPoint.DownloadReplaceWorking,
        OperationPoint.TempWritten,
    };

    [Theory]
    [MemberData(nameof(StepsBeforeWorking))]
    public async Task Download_ErrorInAStep_LeavesWorkingCopyAndBaselineAsTheyWere(OperationPoint failing)
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Working, "rozpracováno", DateTime.UtcNow);
        TempWorkspace.WriteFile(Current, "upraveno v Aktuální", DateTime.UtcNow.AddMinutes(-1));
        TempWorkspace.WriteFile(Server, "kolega", DateTime.UtcNow.AddMinutes(-5));
        var baseline = Clone(_fx.State.Find(_fx.File(Name).Id)!);
        var server = _fx.Ws.DetailedSnapshot(_fx.Ws.Server);
        _fx.OnPoint = (point, _) =>
        {
            if (point == failing)
                throw new IOException("The network name is no longer available.");
        };

        var summary = await _fx.DownloadAsync(null, Name);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("rozpracováno", File.ReadAllText(Working));
        Assert.Equal(baseline, Clone(_fx.State.Find(_fx.File(Name).Id)!));
        Assert.Equal(server, _fx.Ws.DetailedSnapshot(_fx.Ws.Server));
        Assert.Empty(_fx.TempFilesLeft());
        Assert.Contains(_fx.Messages, message => message == TextFormat.Format(Strings.Log_Download_Failed, "Seznam", "The network name is no longer available."));
    }

    [Fact]
    public async Task Download_ErrorAfterCurrent_SaysThatCurrentIsNew()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega", DateTime.UtcNow.AddMinutes(-5));
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.DownloadReplaceWorking)
                throw new IOException("disk full");
        };

        await _fx.DownloadAsync(null, Name);

        Assert.Equal("kolega", File.ReadAllText(Current));
        Assert.Contains(TextFormat.Format(Strings.Log_Download_CurrentAlreadyNew, "Seznam", "Current"), _fx.Messages);
    }

    [Fact]
    public async Task Download_ErrorAtTheBaseline_LeavesCopiesNewAndBaselineOld()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega", DateTime.UtcNow.AddMinutes(-5));
        var old = Clone(_fx.State.Find(_fx.File(Name).Id)!);
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.DownloadBaseline)
                throw new IOException("state");
        };

        var summary = await _fx.DownloadAsync(null, Name);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("kolega", File.ReadAllText(Working));
        Assert.Equal(old, Clone(_fx.State.Find(_fx.File(Name).Id)!));
    }

    [Fact]
    public async Task Download_OtherFilesInTheFolders_StayAsTheyWere()
    {
        _fx.Downloaded(Name);
        TempWorkspace.WriteFile(Server, "kolega", DateTime.UtcNow.AddMinutes(-5));
        var others = new[]
        {
            Path.Combine(_fx.Group.PcRoot, "Working", "Souhrn 2026-10.ods"),
            Path.Combine(_fx.Group.PcRoot, "Current", "Jiný.xlsx"),
            Path.Combine(_fx.BackupFolder, $"Stav {DateTime.UtcNow.Year}-01-01-10-00.ods"),
        };
        foreach (var other in others)
            TempWorkspace.WriteFile(other, "cizí", DateTime.UtcNow.AddDays(-2));
        var before = others.Select(Describe).ToList();

        await _fx.DownloadAsync(null, Name);

        Assert.Equal(before, others.Select(Describe).ToList());
    }

    private static string Describe(string path)
    {
        var file = new FileInfo(path);
        return $"{path} {file.Exists} {(file.Exists ? file.Length : 0)} {(file.Exists ? file.LastWriteTimeUtc : default):O} {(file.Exists ? FileOps.ComputeHash(path) : string.Empty)}";
    }

    [Fact]
    public async Task Download_WorkingFoldersOnAServerNow_WritesNothing()
    {
        _fx.Settings.WorkingFoldersOnNas = true;
        _fx.Group.PcRoot = Path.Combine(_fx.Ws.Pc, "UKÁZKA 1");
        var service = _fx.Service();
        var plan = await service.PlanDownloadAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);
        var everything = _fx.Ws.Snapshot();

        // The root folder is on the network now and its server cannot be found out (rule 5b).
        _fx.Group.PcRoot = @"Q:\UKÁZKA 1";
        _fx.Drives.Network("Q", null);
        var summary = await service.ExecuteDownloadAsync(plan.Items.Where(i => i.CanDownload).ToList(), _fx.State, _fx.Settings, _fx.Drives, _fx.Log, _fx.SaveState, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(summary.NotStarted);
        Assert.Equal(everything, _fx.Ws.Snapshot());
        Assert.Contains(_fx.Entries, entry => entry.Level == LogLevel.Error && entry.Message.EndsWith(Strings.Log_OperationNotStarted[4..], StringComparison.Ordinal));
    }

    /// <summary>
    /// A damaged settings.json in which Backup has the name of Working (docs/bezpecnost.md, finding 9): the yearly move
    /// before the new backup would take the working copy saved last year to the archive. The download does not start.
    /// </summary>
    [Fact]
    public async Task Download_WithSettingsTheWindowWouldRefuse_WritesNothing()
    {
        _fx.UseNameOfWorkingForBackup();
        TempWorkspace.WriteFile(Working, "rozpracováno loni", DateTime.UtcNow.AddYears(-1));
        var everything = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc, _fx.Ws.Server);

        var summary = await _fx.DownloadAsync(null, Name);

        Assert.Equal(everything, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc, _fx.Ws.Server));
        Assert.True(summary.NotStarted);
        Assert.Equal(0, _fx.Saves);
        var error = Assert.Single(_fx.Entries);
        Assert.Equal((LogLevel.Error, TextFormat.Format(Strings.Log_OperationNotStarted, OperationFixture.SameNamesError)), (error.Level, error.Message));
    }

    [Fact]
    public async Task Download_SavesTheStateAfterEveryFile()
    {
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.DownloadReadServer && path.EndsWith("Stav.ods", StringComparison.Ordinal))
                throw new IOException("crash");
        };

        var summary = await _fx.DownloadAsync(null, Name, "Stav.ods");

        Assert.Equal(1, summary.Done);
        Assert.Equal(1, summary.Failed);
        Assert.Equal(1, _fx.Saves);
        Assert.True(_fx.State.Find(_fx.File(Name).Id)!.HasBase);
    }

    private static string Clone(FileSyncState state) => System.Text.Json.JsonSerializer.Serialize(state);
}
