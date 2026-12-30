// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// Download from company (docs/rozbor_m3.md, 2.1 and 3; reference: PlanDownloadAsync, ExecuteDownloadAsync). It reads the
/// server with shared access and writes only into the working folders through <see cref="WorkingWriter"/> – never to the
/// server (CLAUDE.md, rule 1). A working copy with another content is overwritten only after the question and is saved to
/// Backup first (rule 3).
/// </summary>
public sealed partial class ServerSyncService
{
    /// <summary>Every download writes to all of them: the version from the server always goes to Backup too (docs/slozky.md).</summary>
    private static readonly FolderKind[] WrittenByDownload = [FolderKind.Current, FolderKind.Working, FolderKind.Backup, FolderKind.Archive];

    /// <summary>
    /// The preparation of the window of the download: the check of the server and the working folders (as F5), then for
    /// each file whether it can be downloaded, whether it is checked by default and what happens (table 2.1). Only reads.
    /// </summary>
    public Task<DownloadPlan> PlanDownloadAsync(IReadOnlyList<CheckItem> items, SyncStateData state, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        PlanDownloadAsync(items, [], state, progress, cancellationToken);

    /// <summary>
    /// The same with the managed folders after the files (docs/rozbor_m3b.md, 6.1 and 6.2): the check of their trees and
    /// for each folder what happens to its files; the content of the files Not compared is compared on both sides. The
    /// progress counts each folder as one item. A root that stops answering only then is among the unavailable roots of
    /// the round too, so the log gets it once like one that did not answer the check.
    /// </summary>
    public async Task<DownloadPlan> PlanDownloadAsync(IReadOnlyList<CheckItem> items, IReadOnlyList<FolderCheckItem> folders, SyncStateData state, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(state);

        var round = await CheckAsync(items, folders, state, progress, cancellationToken).ConfigureAwait(false);
        var years = new Dictionary<FolderGroup, LinkedYears?>();
        var plan = new List<DownloadPlanItem>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = items[index];
            var check = round.Results[index];
            try
            {
                plan.Add(await PlanDownloadItemAsync(item, check, state.Find(item.File.Id), years, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                plan.Add(new DownloadPlanItem { Item = item, Check = check, Blocked = TextFormat.Format(Strings.Check_Error, ex.Message) });
            }
        }

        var silent = new SilentRoots();
        var folderPlan = new List<FolderDownloadItem>(folders.Count);
        for (var index = 0; index < folders.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            folderPlan.Add(await PlanFolderDownloadAsync(folders[index], round.Folders[index], silent, cancellationToken).ConfigureAwait(false));
        }

        return new DownloadPlan(plan, round.WithUnavailable(silent.Roots)) { Folders = folderPlan };
    }

    private async Task<DownloadPlanItem> PlanDownloadItemAsync(CheckItem item, FileCheckResult check, FileSyncState? state, Dictionary<FolderGroup, LinkedYears?> years, CancellationToken cancellationToken)
    {
        var blocked = BlockedForDownload(item, check);
        if (blocked is not null)
            return new DownloadPlanItem { Item = item, Check = check, Blocked = blocked };

        var baseline = state?.HasBase == true ? state : null;
        var names = item.Names;
        var lines = new List<string>();
        if (check.ServerLastWriteUtc is { } saved)
            lines.Add(TextFormat.Format(Strings.Download_Item_SavedOnServer, LocalTime(saved)));
        if (check.ServerLock is { } serverLock)
            lines.Add(WithAdvice(TextFormat.Format(Strings.Download_Item_ServerLocked, serverLock.Describe()), serverLock));

        // A working copy with another content than the baseline – or without a baseline – is overwritten only with the
        // question; with the same content as the server nothing is lost, so there is no question and no backup (2.1).
        var working = check.WorkingExists ? await FactsAsync(item.WorkingFile!, cancellationToken).ConfigureAwait(false) : FileFacts.Missing;
        var needsQuestion = working.Exists && (baseline is null || check.PcModified == true);
        string? serverHash = null;
        var sameAsServer = false;
        if (needsQuestion)
        {
            serverHash = await TryHashAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false);
            var workingHash = await TryHashAsync(item.WorkingFile!, cancellationToken).ConfigureAwait(false);
            sameAsServer = serverHash is not null && string.Equals(serverHash, workingHash, StringComparison.OrdinalIgnoreCase);
        }

        var overwrites = needsQuestion && !sameAsServer;
        string? warning = null;
        if (overwrites)
        {
            var backupName = BackupName.For(item.FileName, working.LastWriteTimeUtc);
            warning = TextFormat.Format(baseline is null ? Strings.Download_Item_NotDownloadedDiffers : Strings.Download_Item_OverwritesChanges, names.Backup.Trim(), backupName);
        }
        if (sameAsServer)
            lines.Add(Strings.Download_Item_SameAsServer);

        var nothingNew = baseline is not null && working.Exists && check.PcModified != true && check.ServerModified != true;
        if (nothingNew)
            lines.Add(Strings.Download_Item_NothingNew);

        var currentToBackup = await CurrentToBackupAsync(item, check, baseline, serverHash, cancellationToken).ConfigureAwait(false);
        if (currentToBackup is not null)
            lines.Add(TextFormat.Format(Strings.Download_Item_CurrentBackup, names.Current.Trim(), names.Backup.Trim()));

        // The backups of the download in its order; the version from the server is saved with every download.
        DateTime?[] backups = [overwrites ? working.LastWriteTimeUtc : null, currentToBackup, check.ServerLastWriteUtc];
        if (await LinkedYearReasonAsync(item, years, backups.OfType<DateTime>().ToList(), cancellationToken).ConfigureAwait(false) is { } linkedYear)
            return new DownloadPlanItem { Item = item, Check = check, Blocked = linkedYear };

        return new DownloadPlanItem
        {
            Item = item,
            Check = check,
            SelectedByDefault = !overwrites && (baseline is null || !working.Exists || check.ServerModified == true),
            OverwritesChanges = overwrites,
            WorkingSameAsServer = sameAsServer,
            WorkingAtPlan = working,
            Lines = lines,
            Warning = warning,
        };
    }

    /// <summary>Why the file cannot be downloaded (table 2.1), or null.</summary>
    private string? BlockedForDownload(CheckItem item, FileCheckResult check)
    {
        switch (check.State)
        {
            case FileState.Error:
            case FileState.WorkingFoldersUnavailable:
            case FileState.ServerUnavailable:
            case FileState.ServerFileMissing:
            case FileState.NewOnPc:
                return StatusReason(check, WrittenByDownload);
        }

        if (LinkReason(check, WrittenByDownload) is { } link)
            return link;
        if (check.WorkingLock is { } workingLock)
            return WithAdvice(TextFormat.Format(Strings.Download_Blocked_WorkingLocked, workingLock.Describe()), workingLock);
        if (check.CurrentLock is { } currentLock)
            return WithAdvice(TextFormat.Format(Strings.Download_Blocked_CurrentLocked, item.Names.Current.Trim(), currentLock.Describe()), currentLock);
        return null;
    }

    /// <summary>
    /// The last save of the copy in Current that goes to Backup first: it differs from the baseline, or – without one –
    /// from the server. Null when nothing goes there.
    /// </summary>
    private async Task<DateTime?> CurrentToBackupAsync(CheckItem item, FileCheckResult check, FileSyncState? baseline, string? serverHash, CancellationToken cancellationToken)
    {
        if (baseline is not null && !check.CurrentModified)
            return null;

        var current = await FactsAsync(item.CurrentFile!, cancellationToken).ConfigureAwait(false);
        if (!current.Exists)
            return null;
        if (baseline is not null)
            return current.LastWriteTimeUtc;

        serverHash ??= await TryHashAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false);
        var currentHash = await TryHashAsync(item.CurrentFile!, cancellationToken).ConfigureAwait(false);
        return serverHash is null || !string.Equals(serverHash, currentHash, StringComparison.OrdinalIgnoreCase) ? current.LastWriteTimeUtc : null;
    }

    /// <summary>
    /// Downloads the chosen files (docs/rozbor_m3.md, 3). Before the first write the working folders are checked again
    /// (10.1); then file by file: the check right before the write, the version from the server into a local temporary
    /// file, the backups, Current, Working and the baseline, saved at once. A file with an error leaves Working and its
    /// baseline as they were; the server is only read. The items of <paramref name="chosen"/> that overwrite a working
    /// copy with changes were confirmed by the user.
    /// </summary>
    public Task<OperationSummary> ExecuteDownloadAsync(
        IReadOnlyList<DownloadPlanItem> chosen,
        SyncStateData state,
        AppSettings settings,
        IDriveLookup drives,
        AppLog log,
        Action saveState,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ExecuteDownloadAsync(chosen, [], state, settings, drives, log, saveState, progress, cancellationToken);

    /// <summary>
    /// The same with the files of the managed folders chosen in the window after the managed files (docs/rozbor_m3b.md,
    /// 6.3): the check of the working folders once before the first write, then folder by folder. What is left out because
    /// the server or the working folders do not answer has one line at the end (<see cref="FolderOutage"/>). Into the
    /// working folders only through <see cref="WorkingWriter"/>, nothing to the server.
    /// </summary>
    public async Task<OperationSummary> ExecuteDownloadAsync(
        IReadOnlyList<DownloadPlanItem> chosen,
        IReadOnlyList<FolderDownloadChoice> folders,
        SyncStateData state,
        AppSettings settings,
        IDriveLookup drives,
        AppLog log,
        Action saveState,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(saveState);

        var summary = new OperationSummary();
        var files = chosen.Where(item => item.CanDownload).ToList();
        var folderWork = folders.Where(choice => choice.Folder.CanDownload && choice.Files.Count > 0).ToList();
        if (files.Count == 0 && folderWork.Count == 0)
            return summary;

        var groups = files.Select(file => file.Item.Group).Concat(folderWork.Select(choice => choice.Folder.Item.Group));
        if (!WorkingFoldersAllowed(settings, groups, drives, log))
        {
            summary.NotStarted = true;
            return summary;
        }

        var writes = NewWrites(log);
        if (files.Count > 0)
        {
            var local = new LocalTemp(LocalTempFolder);
            local.Prepare();
            for (var index = 0; index < files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new OperationProgress(index + 1, OperationPhase.Working));
                var planned = files[index];
                try
                {
                    Count(summary, await DownloadOneAsync(planned, state, local, writes, log, saveState, cancellationToken).ConfigureAwait(false));
                }
                catch (LinkedFolderException ex)
                {
                    Count(summary, Skip(log, Strings.Log_Download_Skipped, planned.Item.File.EffectiveName, ex.Message));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    summary.Failed++;
                    log.Error(TextFormat.Format(Strings.Log_Download_Failed, planned.Item.File.EffectiveName, ReasonOf(ex)));
                }
            }
        }

        var number = files.Count;
        var outage = new FolderOutage(log, upload: false);
        try
        {
            foreach (var choice in folderWork)
            {
                cancellationToken.ThrowIfCancellationRequested();
                number = await DownloadFolderAsync(choice, number, state, writes, log, saveState, outage, summary, progress, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            outage.Write(summary);
        }

        return summary;
    }

    private async Task<FileOutcome> DownloadOneAsync(DownloadPlanItem planned, SyncStateData state, LocalTemp local, WriteSettings writes, AppLog log, Action saveState, CancellationToken cancellationToken)
    {
        var item = planned.Item;
        var name = item.File.EffectiveName;
        var names = item.Names;
        var baseline = state.Find(item.File.Id) is { HasBase: true } found ? found : null;

        // 1. Right before the first write: the working folders answer, nothing is open, the working copy is as in the window.
        Checkpoint?.Invoke(OperationPoint.DownloadRecheck, item.WorkingFile!);
        var probe = NewRound(ProbeTimeout);
        if (!await probe.IsRootReachableAsync(item.WorkingRoot!).ConfigureAwait(false))
            return Skip(log, Strings.Log_Download_Skipped, name, WorkingFoldersUnavailable(item));
        if (await LockAsync(item.WorkingFile!, cancellationToken).ConfigureAwait(false) is { } workingLock)
            return Skip(log, Strings.Log_Download_Skipped, name, WithAdvice(TextFormat.Format(Strings.Download_Blocked_WorkingLocked, workingLock.Describe()), workingLock));
        if (await LockAsync(item.CurrentFile!, cancellationToken).ConfigureAwait(false) is { } currentLock)
            return Skip(log, Strings.Log_Download_Skipped, name, WithAdvice(TextFormat.Format(Strings.Download_Blocked_CurrentLocked, names.Current.Trim(), currentLock.Describe()), currentLock));

        var working = await FactsAsync(item.WorkingFile!, cancellationToken).ConfigureAwait(false);
        if (!planned.OverwritesChanges && !SameFacts(working, planned.WorkingAtPlan))
            return Skip(log, Strings.Log_Download_Skipped, name, Strings.Reason_WorkingChangedMeanwhile);

        // No folder of the steps below is a link (CLAUDE.md, rule 10): found out now, nothing is left half done. The
        // writer looks again before each write.
        var writer = new WorkingWriter(item, log, writes);
        foreach (var folder in new[] { item.CurrentFolder!, item.WorkingFolder!, item.BackupFolder!, item.ArchiveFolder! })
            await writer.EnsureNoLinkAsync(folder, cancellationToken).ConfigureAwait(false);

        // 2. The version from the server into a local temporary file: the facts before and after must be the same.
        Checkpoint?.Invoke(OperationPoint.DownloadReadServer, item.ServerFile!);
        if (!await probe.IsRootReachableAsync(item.ServerFolder!).ConfigureAwait(false))
            return Skip(log, Strings.Log_Download_Skipped, name, ServerUnavailable());
        var before = await FactsAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false);
        if (!before.Exists)
            return Skip(log, Strings.Log_Download_Skipped, name, Strings.Reason_FileDisappeared);

        WrittenTemp? server = null;
        var currentReplaced = false;
        try
        {
            server = await local.CopyInAsync(item.ServerFile!, writes, cancellationToken).ConfigureAwait(false);
            Checkpoint?.Invoke(OperationPoint.DownloadServerRead, item.ServerFile!);
            var after = await FactsAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false);
            if (!SameFacts(before, after) || server.Length != before.Length)
                return Skip(log, Strings.Log_Download_Skipped, name, Strings.Reason_ChangedWhileReading);
            await LocalTemp.VerifyAsync(server, NoProgressTimeout, cancellationToken).ConfigureAwait(false);

            // 3. The working copy with another content to Backup (only when the user agreed).
            if (planned.OverwritesChanges && working.Exists)
            {
                Checkpoint?.Invoke(OperationPoint.DownloadBackupWorking, item.WorkingFile!);
                var backup = await writer.BackupAsync(item.WorkingFile!, BackupName.For(item.FileName, working.LastWriteTimeUtc), working.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
                LogBackup(log, name, backup, Strings.Log_WorkingBackedUp);
            }

            // 4. The copy in Current that differs to Backup, without a question.
            var current = await FactsAsync(item.CurrentFile!, cancellationToken).ConfigureAwait(false);
            if (await CurrentDiffersAsync(item.CurrentFile!, current, baseline?.CurrentLength, baseline?.CurrentLastWriteUtc, baseline?.BaseHash, server.Hash, cancellationToken).ConfigureAwait(false))
            {
                Checkpoint?.Invoke(OperationPoint.DownloadBackupCurrent, item.CurrentFile!);
                var backup = await writer.BackupAsync(item.CurrentFile!, BackupName.For(item.FileName, current.LastWriteTimeUtc), current.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
                if (backup.AlreadyThere)
                    log.Info(TextFormat.Format(Strings.Log_BackupAlreadyThere, name, backup.Path));
                else
                    log.Info(TextFormat.Format(Strings.Log_CurrentBackedUp, name, names.Current.Trim(), Path.GetFileName(backup.Path), Path.GetDirectoryName(backup.Path)));
            }

            // 5. The version from the server to Backup with the time of its save on the server.
            Checkpoint?.Invoke(OperationPoint.DownloadBackupServerVersion, server.Path);
            var serverBackup = await writer.BackupAsync(server.Path, BackupName.For(item.FileName, before.LastWriteTimeUtc), before.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
            LogBackup(log, name, serverBackup, Strings.Log_ServerVersionBackedUp);

            // 6. and 7. Current, then Working – each over a temporary file and the rename.
            Checkpoint?.Invoke(OperationPoint.DownloadReplaceCurrent, item.CurrentFile!);
            await writer.ReplaceAsync(server.Path, item.CurrentFile!, before.LastWriteTimeUtc, server.Hash, cancellationToken).ConfigureAwait(false);
            currentReplaced = true;
            Checkpoint?.Invoke(OperationPoint.DownloadReplaceWorking, item.WorkingFile!);
            await writer.ReplaceAsync(server.Path, item.WorkingFile!, before.LastWriteTimeUtc, server.Hash, cancellationToken).ConfigureAwait(false);

            // 8. The baseline from the facts read back from the copies, saved at once.
            Checkpoint?.Invoke(OperationPoint.DownloadBaseline, item.WorkingFile!);
            var workingAfter = await FactsAsync(item.WorkingFile!, cancellationToken).ConfigureAwait(false);
            var currentAfter = await FactsAsync(item.CurrentFile!, cancellationToken).ConfigureAwait(false);
            var record = state.Get(item.File.Id);
            record.ServerLastWriteUtc = before.LastWriteTimeUtc;
            record.ServerLength = before.Length;
            record.BaseHash = server.Hash;
            record.PcLastWriteUtc = workingAfter.Exists ? workingAfter.LastWriteTimeUtc : null;
            record.PcLength = workingAfter.Exists ? workingAfter.Length : null;
            record.CurrentLastWriteUtc = currentAfter.Exists ? currentAfter.LastWriteTimeUtc : null;
            record.CurrentLength = currentAfter.Exists ? currentAfter.Length : null;
            record.LastDownloadUtc = Clock.GetUtcNow().UtcDateTime;
            record.LastArchivePath = serverBackup.Path;
            saveState();

            if (planned.Check.ServerLock is { } serverLock)
                log.Info(TextFormat.Format(Strings.Log_Download_ServerLocked, name, serverLock.Describe()));
            log.Success(TextFormat.Format(Strings.Log_Downloaded, name, item.CurrentFile, item.WorkingFile));
            return FileOutcome.Done;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && currentReplaced)
        {
            log.Error(TextFormat.Format(Strings.Log_Download_Failed, name, ReasonOf(ex)));
            log.Info(TextFormat.Format(Strings.Log_Download_CurrentAlreadyNew, name, names.Current.Trim()));
            return FileOutcome.Failed;
        }
        finally
        {
            LocalTemp.Discard(server);
        }
    }

    private static void LogBackup(AppLog log, string name, BackupTargetResult backup, string format)
    {
        if (backup.AlreadyThere)
            log.Info(TextFormat.Format(Strings.Log_BackupAlreadyThere, name, backup.Path));
        else
            log.Info(TextFormat.Format(format, name, Path.GetFileName(backup.Path), Path.GetDirectoryName(backup.Path)));
    }
}
