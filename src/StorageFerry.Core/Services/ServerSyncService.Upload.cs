// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// Upload to company (docs/rozbor_m3.md, 2.2 and 4; reference: PrepareUploadAsync, ExecuteUploadAsync) – the only code
/// that writes to the company server (CLAUDE.md, rule 1), and only after the user confirmed the window. The file on the
/// server changes in one step only, the rename of a verified temporary file next to it; before that the lock and the
/// baseline are checked again right before the write and the previous version is saved to the Backup on the server
/// (rule 2). Any error before the rename leaves the file on the server as it was.
/// </summary>
public sealed partial class ServerSyncService
{
    /// <summary>A version that is not known (no Subject) in the window; a symbol, the same in every language.</summary>
    private const string NoVersion = "–";

    /// <summary>
    /// The preparation of the window of the upload: the check (as F5), then the working copies with changes – those that
    /// can be uploaded with both writes to the server, the others with the reason (table 2.2). Only reads.
    /// </summary>
    public Task<UploadPlan> PrepareUploadAsync(IReadOnlyList<CheckItem> items, SyncStateData state, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        PrepareUploadAsync(items, [], state, progress, cancellationToken);

    /// <summary>
    /// The same with the managed folders after the files (docs/rozbor_m3b.md, 7.1 and 7.2): the check of their trees and
    /// for each folder with changes what happens to its files. Reads only what F5 reads and the marks "file from the
    /// internet" of what can be uploaded; the end of all listings is the start of the gap before the check right before the
    /// write (8).
    /// </summary>
    public async Task<UploadPlan> PrepareUploadAsync(IReadOnlyList<CheckItem> items, IReadOnlyList<FolderCheckItem> folders, SyncStateData state, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(state);

        var round = await CheckAsync(items, folders, state, progress, cancellationToken).ConfigureAwait(false);
        var preparedAt = Clock.GetUtcNow().UtcDateTime;
        var years = new Dictionary<FolderGroup, LinkedYears?>();
        var silent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<UploadCandidate>();
        for (var index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = items[index];
            var check = round.Results[index];
            try
            {
                if (await PrepareUploadItemAsync(item, check, state.Find(item.File.Id), years, silent, cancellationToken).ConfigureAwait(false) is { } candidate)
                    candidates.Add(candidate);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                candidates.Add(new UploadCandidate { Item = item, Check = check, Blocked = TextFormat.Format(Strings.Check_Error, ex.Message) });
            }
        }

        var folderPlan = new List<FolderUploadItem>();
        for (var index = 0; index < folders.Count; index++)
        {
            if (await PlanFolderUploadAsync(folders[index], round.Folders[index], silent, cancellationToken).ConfigureAwait(false) is { } planned)
                folderPlan.Add(planned);
        }

        return new UploadPlan(candidates, round, preparedAt) { Folders = folderPlan };
    }

    /// <summary>
    /// Whether the copy in the working folders is marked as a file from the internet: the window says so, because it shows
    /// everything that is written to the server, and the mark goes there too (CLAUDE.md, rules 1 and 13). Nothing is said
    /// when it cannot be found out, and a disk or NAS that does not answer is not asked again; the upload reads the mark
    /// itself.
    /// </summary>
    /// <param name="path">The working copy, or the copy of a file of a managed folder.</param>
    /// <param name="silent">The roots that did not answer in this preparation.</param>
    /// <param name="cancellationToken">Ends the preparation.</param>
    private async Task<bool> IsFromInternetAsync(string path, HashSet<string> silent, CancellationToken cancellationToken)
    {
        var root = ReachabilityCache.RootOf(path) ?? path;
        if (silent.Contains(root))
            return false;

        try
        {
            return await FreshAsync(() => FreshReader.ReadInternetZone(path), cancellationToken).ConfigureAwait(false) is not null;
        }
        catch (TimeoutException)
        {
            silent.Add(root);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<UploadCandidate?> PrepareUploadItemAsync(CheckItem item, FileCheckResult check, FileSyncState? state, Dictionary<FolderGroup, LinkedYears?> years, HashSet<string> silent, CancellationToken cancellationToken)
    {
        var baseline = state?.HasBase == true ? state : null;
        UploadCandidate Blocked(string reason) => new() { Item = item, Check = check, Blocked = reason };

        if (check.State is FileState.Error or FileState.WorkingFoldersUnavailable)
            return Blocked(StatusReason(check, FolderKind.ServerBackup, FolderKind.Current, FolderKind.Working, FolderKind.Backup, FolderKind.Archive));
        if (!check.WorkingExists || (baseline is not null && check.PcModified != true))
            return null;
        if (check.WorkingLock is { } workingLock)
            return Blocked(WithAdvice(TextFormat.Format(Strings.Upload_Blocked_WorkingLocked, workingLock.Describe()), workingLock));
        if (check.State is FileState.ServerUnavailable or FileState.ServerFileMissing)
            return Blocked(check.Detail);

        var working = await FactsAsync(item.WorkingFile!, cancellationToken).ConfigureAwait(false);
        var versions = check.PcVersion is null && check.ServerVersion is null
            ? null
            : TextFormat.Format(Strings.Upload_Item_Versions, check.PcVersion ?? NoVersion, check.ServerVersion ?? NoVersion);

        // From Working the upload only reads, so a link there does not matter (CLAUDE.md, rule 10).
        if (check.State is FileState.NewOnPc)
        {
            if (LinkReason(check, FolderKind.Current, FolderKind.Backup, FolderKind.Archive) is { } linkOnPc)
                return Blocked(linkOnPc);
            if (await LinkedYearReasonAsync(item, years, [working.LastWriteTimeUtc], cancellationToken).ConfigureAwait(false) is { } yearOfNew)
                return Blocked(yearOfNew);

            var lines = new List<string> { TextFormat.Format(Strings.Upload_Item_NewFile, item.ServerFile, LocalTime(working.LastWriteTimeUtc)) };
            if (await IsFromInternetAsync(item.WorkingFile!, silent, cancellationToken).ConfigureAwait(false))
                lines.Add(Strings.Upload_Item_FromInternet);
            if (versions is not null)
                lines.Add(versions);
            return new UploadCandidate { Item = item, Check = check, IsNewOnServer = true, Lines = lines };
        }

        if (baseline is null)
        {
            // Not downloaded by the application: nothing to upload when the content is the same, otherwise it is not known
            // whether the file changed on the server (reference).
            var serverHash = await TryHashAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false);
            var workingHash = await TryHashAsync(item.WorkingFile!, cancellationToken).ConfigureAwait(false);
            return serverHash is not null && string.Equals(serverHash, workingHash, StringComparison.OrdinalIgnoreCase)
                ? null
                : Blocked(Strings.Upload_Blocked_NotDownloaded);
        }

        if (LinkReason(check, FolderKind.ServerBackup, FolderKind.Current, FolderKind.Backup, FolderKind.Archive) is { } link)
            return Blocked(link);
        if (check.ServerLock is { } serverLock)
            return Blocked(WithAdvice(TextFormat.Format(Strings.Upload_Blocked_ServerLocked, serverLock.Describe()), serverLock));
        if (check.ServerModified == true)
            return Blocked(TextFormat.Format(Strings.Upload_Blocked_ChangedOnServer, LocalTime(check.ServerLastWriteUtc ?? DateTime.UtcNow)));

        // The previous version must be exactly the downloaded one: its SHA-256 is the baseline (4.1, step 4).
        var hash = await TryHashAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false);
        if (hash is null)
            return Blocked(TextFormat.Format(Strings.Check_StoppedAnswering, item.ServerFolder, Seconds(ReadTimeout)));
        if (!string.Equals(hash, baseline.BaseHash, StringComparison.OrdinalIgnoreCase))
            return Blocked(Strings.Upload_Blocked_ContentNotBase);
        if (await LinkedYearReasonAsync(item, years, [working.LastWriteTimeUtc], cancellationToken).ConfigureAwait(false) is { } linkedYear)
            return Blocked(linkedYear);

        var server = await FactsAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false);
        var backup = await BackupTarget.ResolveAsync(item.ServerBackupFolder!, BackupName.For(item.FileName, server.LastWriteTimeUtc), server.Length, hash, cancellationToken)
            .WaitAsync(NoProgressTimeout, cancellationToken).ConfigureAwait(false);
        var writes = new List<string>
        {
            TextFormat.Format(backup.AlreadyThere ? Strings.Upload_Item_ServerBackupExists : Strings.Upload_Item_ServerBackup, backup.Path),
            TextFormat.Format(Strings.Upload_Item_NewVersion, item.ServerFile, LocalTime(working.LastWriteTimeUtc)),
        };
        if (await IsFromInternetAsync(item.WorkingFile!, silent, cancellationToken).ConfigureAwait(false))
            writes.Add(Strings.Upload_Item_FromInternet);
        if (versions is not null)
            writes.Add(versions);

        return new UploadCandidate
        {
            Item = item,
            Check = check,
            ServerBackupPath = backup.Path,
            ServerBackupExists = backup.AlreadyThere,
            Lines = writes,
        };
    }

    /// <summary>
    /// Uploads the files the user confirmed (docs/rozbor_m3.md, 4.1). Before the first write the working folders are
    /// checked again (10.1); then file by file: the snapshot of the working copy, the check of the server, the backup of
    /// the working copy, the backup of the previous version on the server, the new version into a temporary file next to
    /// the target, the check right before the write and the rename, the baseline (saved at once) and Current.
    /// </summary>
    /// <param name="preparedAtUtc">End of the preparation: the check right before the write comes at least <see cref="FinalCheckGap"/> later.</param>
    public Task<OperationSummary> ExecuteUploadAsync(
        IReadOnlyList<UploadCandidate> chosen,
        DateTime preparedAtUtc,
        SyncStateData state,
        AppSettings settings,
        IDriveLookup drives,
        AppLog log,
        Action saveState,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ExecuteUploadAsync(chosen, [], preparedAtUtc, state, settings, drives, log, saveState, progress, cancellationToken);

    /// <summary>
    /// The same with the managed folders after the files (docs/rozbor_m3b.md, 7.3): the files the user checked in the
    /// window, each written without a backup over a temporary file next to its target, after the check right before the
    /// write; only the subfolders the window showed are created. The only writes to the server besides the managed files.
    /// What is left out because the server or the working folders do not answer has one line at the end (<see cref="FolderOutage"/>).
    /// </summary>
    /// <param name="preparedAtUtc">End of the preparation: the check right before the write comes at least <see cref="FinalCheckGap"/> later.</param>
    public async Task<OperationSummary> ExecuteUploadAsync(
        IReadOnlyList<UploadCandidate> chosen,
        IReadOnlyList<FolderUploadChoice> folders,
        DateTime preparedAtUtc,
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
        var files = chosen.Where(candidate => candidate.CanUpload).ToList();
        var folderWork = folders.Where(choice => choice.Folder.CanUpload && choice.Files.Count > 0).ToList();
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
                var candidate = files[index];
                try
                {
                    Count(summary, await UploadOneAsync(candidate, index + 1, preparedAtUtc, state, local, writes, log, saveState, progress, cancellationToken).ConfigureAwait(false));
                }
                catch (LinkedFolderException ex)
                {
                    Count(summary, Skip(log, Strings.Log_Upload_Skipped, candidate.Item.File.EffectiveName, ex.Message));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    summary.Failed++;
                    log.Error(TextFormat.Format(Strings.Log_Upload_Failed, candidate.Item.File.EffectiveName, ReasonOf(ex)));
                }
            }
        }

        var number = files.Count;
        var outage = new FolderOutage(log, upload: true);
        try
        {
            foreach (var choice in folderWork)
            {
                cancellationToken.ThrowIfCancellationRequested();
                number = await UploadFolderAsync(choice, number, preparedAtUtc, state, writes, log, saveState, outage, summary, progress, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            outage.Write(summary);
        }

        return summary;
    }

    private async Task<FileOutcome> UploadOneAsync(
        UploadCandidate candidate,
        int number,
        DateTime preparedAtUtc,
        SyncStateData state,
        LocalTemp local,
        WriteSettings writes,
        AppLog log,
        Action saveState,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var item = candidate.Item;
        var name = item.File.EffectiveName;
        var baseline = state.Find(item.File.Id) is { HasBase: true } found ? found : null;
        if (!candidate.IsNewOnServer && baseline is null)
            return Skip(log, Strings.Log_Upload_Skipped, name, Strings.Upload_Blocked_NotDownloaded);

        // The baseline as it was before this upload (the record changes in step 8).
        var old = new Baseline(baseline?.ServerLength, baseline?.ServerLastWriteUtc, baseline?.BaseHash, baseline?.CurrentLength, baseline?.CurrentLastWriteUtc);

        // 1. The snapshot of the working copy: one stable content for the Backup, the server and Current.
        Checkpoint?.Invoke(OperationPoint.UploadSnapshot, item.WorkingFile!);
        var probe = NewRound(ProbeTimeout);
        if (!await probe.IsRootReachableAsync(item.WorkingRoot!).ConfigureAwait(false))
            return Skip(log, Strings.Log_Upload_Skipped, name, WorkingFoldersUnavailable(item));
        if (await LockAsync(item.WorkingFile!, cancellationToken).ConfigureAwait(false) is { } workingLock)
            return Skip(log, Strings.Log_Upload_Skipped, name, WithAdvice(TextFormat.Format(Strings.Upload_Blocked_WorkingLocked, workingLock.Describe()), workingLock));
        var working = await FactsAsync(item.WorkingFile!, cancellationToken).ConfigureAwait(false);
        if (!working.Exists)
            return Skip(log, Strings.Log_Upload_Skipped, name, Strings.Check_PcFileMissing);

        WrittenTemp? snapshot = null;
        try
        {
            snapshot = await local.CopyInAsync(item.WorkingFile!, writes, cancellationToken).ConfigureAwait(false);
            var workingAfter = await FactsAsync(item.WorkingFile!, cancellationToken).ConfigureAwait(false);
            if (!SameFacts(working, workingAfter) || snapshot.Length != working.Length)
                return Skip(log, Strings.Log_Upload_Skipped, name, Strings.Reason_WorkingChangedWhileReading);
            await LocalTemp.VerifyAsync(snapshot, NoProgressTimeout, cancellationToken).ConfigureAwait(false);
            if (old.Hash is not null && string.Equals(snapshot.Hash, old.Hash, StringComparison.OrdinalIgnoreCase))
                return Skip(log, Strings.Log_Upload_Skipped, name, Strings.Reason_NothingToUpload);

            // 2. The server: it answers, the main folder is there, the file is still the version of the baseline.
            Checkpoint?.Invoke(OperationPoint.UploadRecheck, item.ServerFile!);
            if (!await probe.IsRootReachableAsync(item.ServerFolder!).ConfigureAwait(false))
                return Skip(log, Strings.Log_Upload_Skipped, name, ServerUnavailable());
            switch (await probe.ProbeAsync(item.ServerFolder!).ConfigureAwait(false))
            {
                case DirectoryState.Missing:
                    return Skip(log, Strings.Log_Upload_Skipped, name, TextFormat.Format(Strings.Check_ServerMainFolderMissing, item.ServerFolder));
                case DirectoryState.Unavailable:
                    return Skip(log, Strings.Log_Upload_Skipped, name, ServerUnavailable());
            }

            var serverNow = await FactsAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false);
            if (ServerProblem(candidate, serverNow, old) is { } problem)
                return Skip(log, Strings.Log_Upload_Skipped, name, problem);

            // No folder of the steps below is a link (CLAUDE.md, rule 10): found out now, nothing is left half done. The
            // writers look again before each write; Working is only read.
            var writer = new WorkingWriter(item, log, writes);
            var server = new ServerWriter(item, log, writes);
            foreach (var folder in new[] { item.BackupFolder!, item.ArchiveFolder!, item.CurrentFolder! })
                await writer.EnsureNoLinkAsync(folder, cancellationToken).ConfigureAwait(false);
            if (!candidate.IsNewOnServer)
                await server.EnsureBackupIsNoLinkAsync(cancellationToken).ConfigureAwait(false);

            // 3. The working copy to the Backup in the working folders.
            Checkpoint?.Invoke(OperationPoint.UploadBackupWorking, item.WorkingFile!);
            var workingBackup = await writer.BackupAsync(snapshot.Path, BackupName.For(item.FileName, working.LastWriteTimeUtc), working.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
            LogBackup(log, name, workingBackup, Strings.Log_WorkingBackedUp);

            // 4. Write 1 to the server: the previous version to the Backup on the server.
            string? serverBackup = null;
            if (!candidate.IsNewOnServer)
            {
                Checkpoint?.Invoke(OperationPoint.UploadServerBackup, item.ServerFile!);
                var (backupPath, isBaseline) = await BackupOnServerAsync(server, item, serverNow, old.Hash!, log, name, cancellationToken).ConfigureAwait(false);
                serverBackup = backupPath;
                if (!isBaseline)
                    return Skip(log, Strings.Log_Upload_Skipped, name, Strings.Upload_Blocked_ContentNotBase);
            }

            // 5.–7. Write 2: the new version over a temporary file, the check right before the write and the rename.
            if (await ReplaceOnServerAsync(server, candidate, snapshot, working, old, number, preparedAtUtc, log, name, progress, cancellationToken).ConfigureAwait(false) is { } notReplaced)
                return notReplaced;
            log.Success(TextFormat.Format(candidate.IsNewOnServer ? Strings.Log_UploadedNew : Strings.Log_Uploaded, name, item.ServerFile));

            // 8. The baseline – the file on the server is the uploaded version now; saved at once.
            Checkpoint?.Invoke(OperationPoint.UploadBaseline, item.ServerFile!);
            var record = state.Get(item.File.Id);
            try
            {
                var serverAfter = await FactsAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false);
                record.ServerLastWriteUtc = serverAfter.LastWriteTimeUtc;
                record.ServerLength = serverAfter.Length;
                record.BaseHash = snapshot.Hash;
                record.PcLastWriteUtc = working.LastWriteTimeUtc;
                record.PcLength = working.Length;
                record.CurrentLastWriteUtc = null;
                record.CurrentLength = null;
                record.LastUploadUtc = Clock.GetUtcNow().UtcDateTime;
                if (serverBackup is not null)
                    record.LastArchivePath = serverBackup;
                saveState();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.Error(TextFormat.Format(Strings.Log_Upload_StateNotSaved, name, ReasonOf(ex)));
                return FileOutcome.Done;
            }

            // 9. Current gets the uploaded version (a copy that differs goes to the Backup first).
            await UpdateCurrentAsync(writer, item, snapshot, working, old, record, log, name, saveState, cancellationToken).ConfigureAwait(false);
            return FileOutcome.Done;
        }
        finally
        {
            LocalTemp.Discard(snapshot);
        }
    }

    /// <summary>Why the file on the server may not be replaced now, or null: a new file must not be there, an existing one must be the baseline.</summary>
    private static string? ServerProblem(UploadCandidate candidate, FileFacts server, Baseline old)
    {
        if (candidate.IsNewOnServer)
            return server.Exists ? Strings.Reason_FileAppeared : null;
        if (!server.Exists)
            return Strings.Reason_FileDisappeared;
        return MatchesBaseline(server, old.Length, old.Time) ? null : TextFormat.Format(Strings.Reason_ChangedMeanwhile, LocalTime(server.LastWriteTimeUtc));
    }

    /// <summary>
    /// Write 1 (4.1, step 4): the folder Backup on the server when it is missing, the file on the server read with shared
    /// access into a temporary file in the main folder, the backup of the same content not twice, otherwise the temporary
    /// file read back and renamed into the Backup without an overwrite. Returns the backup and whether the content was
    /// the baseline – a backup of another content stays, it is a real version from the server.
    /// </summary>
    private async Task<(string Path, bool IsBaseline)> BackupOnServerAsync(ServerWriter server, CheckItem item, FileFacts serverNow, string baseHash, AppLog log, string name, CancellationToken cancellationToken)
    {
        await server.EnsureBackupFolderAsync(cancellationToken).ConfigureAwait(false);
        WrittenTemp? copy = null;
        try
        {
            copy = await server.CopyCurrentToTempAsync(serverNow.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
            var isBaseline = string.Equals(copy.Hash, baseHash, StringComparison.OrdinalIgnoreCase);
            var target = await BackupTarget.ResolveAsync(server.BackupFolder, BackupName.For(item.FileName, serverNow.LastWriteTimeUtc), copy.Length, copy.Hash, cancellationToken)
                .WaitAsync(NoProgressTimeout, cancellationToken).ConfigureAwait(false);
            if (target.AlreadyThere)
            {
                server.TryDelete(copy);
                copy = null;
                log.Info(TextFormat.Format(Strings.Log_BackupAlreadyThere, name, target.Path));
            }
            else
            {
                await server.VerifyAsync(copy, copy.Hash, cancellationToken).ConfigureAwait(false);
                Checkpoint?.Invoke(OperationPoint.UploadServerBackupRename, target.Path);
                await server.MoveIntoBackupAsync(copy, target.Path, cancellationToken).ConfigureAwait(false);
                copy = null;
                log.Info(TextFormat.Format(Strings.Log_ServerBackupSaved, name, Path.GetFileName(target.Path), server.BackupFolder));
            }

            return (target.Path, isBaseline);
        }
        catch
        {
            server.TryDelete(copy);
            throw;
        }
    }

    /// <summary>
    /// Write 2 (4.1, steps 5–7): the new version into a temporary file next to the target, its SHA-256 read back, the
    /// wait for the gap after the listing, the check right before the write (the lock by name, the facts through an open
    /// handle) and the rename – tried again when another program holds the target, each time after the check. Returns null
    /// when the file on the server is the new version; otherwise the temporary file is deleted, the file on the server is
    /// unchanged and the outcome is logged (or the error goes to the caller).
    /// </summary>
    private async Task<FileOutcome?> ReplaceOnServerAsync(
        ServerWriter server,
        UploadCandidate candidate,
        WrittenTemp snapshot,
        FileFacts working,
        Baseline old,
        int number,
        DateTime preparedAtUtc,
        AppLog log,
        string name,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var item = candidate.Item;
        Checkpoint?.Invoke(OperationPoint.UploadNewVersion, item.ServerFile!);
        WrittenTemp? upload = null;
        try
        {
            upload = await server.WriteNewVersionAsync(snapshot.Path, working.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
            try
            {
                if (!string.Equals(upload.Hash, snapshot.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new HashMismatchException(upload.Path);
                await server.VerifyAsync(upload, snapshot.Hash, cancellationToken).ConfigureAwait(false);
            }
            catch (HashMismatchException)
            {
                server.TryDelete(upload);
                upload = null;
                log.Error(TextFormat.Format(Strings.Log_Upload_HashMismatch, name));
                return FileOutcome.Failed;
            }

            var wait = preparedAtUtc + FinalCheckGap - Clock.GetUtcNow().UtcDateTime;
            if (wait > TimeSpan.Zero)
            {
                progress?.Report(new OperationProgress(number, OperationPhase.FinalCheck));
                await Task.Delay(wait, Clock, cancellationToken).ConfigureAwait(false);
                progress?.Report(new OperationProgress(number, OperationPhase.Working));
            }

            var temporary = upload;
            for (var attempt = 1; ; attempt++)
            {
                Checkpoint?.Invoke(OperationPoint.UploadFinalCheck, item.ServerFile!);
                if (await FinalCheckAsync(candidate, temporary, old, cancellationToken).ConfigureAwait(false) is { } problem)
                {
                    server.TryDelete(temporary);
                    upload = null;
                    return Skip(log, Strings.Log_Upload_Skipped, name, problem);
                }

                Checkpoint?.Invoke(OperationPoint.UploadRename, item.ServerFile!);
                try
                {
                    server.Replace(temporary, overwrite: !candidate.IsNewOnServer);
                    upload = null;
                    return null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // When the connection broke, the server may have renamed anyway: the temporary file is gone and the
                    // file has the size and the time of the new version.
                    if (await RenameHappenedAsync(item.ServerFile!, temporary, working, cancellationToken).ConfigureAwait(false))
                    {
                        upload = null;
                        return null;
                    }

                    if (WorkingWriter.IsInUse(ex) && attempt < RenameAttempts)
                    {
                        await Task.Delay(RenamePause, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (candidate.IsNewOnServer && (await FactsAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false)).Exists)
                    {
                        server.TryDelete(temporary);
                        upload = null;
                        return Skip(log, Strings.Log_Upload_Skipped, name, Strings.Reason_FileAppeared);
                    }

                    throw;
                }
            }
        }
        catch when (upload is not null)
        {
            server.TryDelete(upload);
            throw;
        }
    }

    /// <summary>The check right before the write (docs/rozbor_m3.md, 5.2), or null when the file may be replaced now.</summary>
    private async Task<string?> FinalCheckAsync(UploadCandidate candidate, WrittenTemp upload, Baseline old, CancellationToken cancellationToken)
    {
        var item = candidate.Item;
        if (!await NewRound(ProbeTimeout).IsRootReachableAsync(item.ServerFolder!).ConfigureAwait(false))
            return ServerUnavailable();
        if (await LockAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false) is { } serverLock)
            return WithAdvice(TextFormat.Format(Strings.Check_ServerLocked, serverLock.Describe()), serverLock);

        var server = await FactsAsync(item.ServerFile!, cancellationToken).ConfigureAwait(false);
        if (ServerProblem(candidate, server, old) is { } problem)
            return problem;

        var temporary = await FactsAsync(upload.Path, cancellationToken).ConfigureAwait(false);
        return temporary.Exists && temporary.Length == upload.Length ? null : Strings.Reason_HashMismatch;
    }

    /// <summary>After a failed rename: the temporary file is gone and the file on the server is the new version (size and time of the copy).</summary>
    private async Task<bool> RenameHappenedAsync(string target, WrittenTemp upload, FileFacts working, CancellationToken cancellationToken)
    {
        try
        {
            if ((await FactsAsync(upload.Path, cancellationToken).ConfigureAwait(false)).Exists)
                return false;
            var server = await FactsAsync(target, cancellationToken).ConfigureAwait(false);
            return server.Exists && server.Length == upload.Length && FileOps.TimesEqual(server.LastWriteTimeUtc, working.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Step 9: Current gets the uploaded version; an open copy is not overwritten, a copy that differs goes to Backup first.</summary>
    private async Task UpdateCurrentAsync(WorkingWriter writer, CheckItem item, WrittenTemp snapshot, FileFacts working, Baseline old, FileSyncState record, AppLog log, string name, Action saveState, CancellationToken cancellationToken)
    {
        var currentName = item.Names.Current.Trim();
        Checkpoint?.Invoke(OperationPoint.UploadCurrent, item.CurrentFile!);
        try
        {
            if (await LockAsync(item.CurrentFile!, cancellationToken).ConfigureAwait(false) is { } currentLock)
            {
                log.Warning(TextFormat.Format(Strings.Log_CurrentNotUpdated, name, currentName, currentLock.Describe()));
                return;
            }

            var current = await FactsAsync(item.CurrentFile!, cancellationToken).ConfigureAwait(false);
            if (await CurrentDiffersAsync(item.CurrentFile!, current, old.CurrentLength, old.CurrentTime, old.Hash, snapshot.Hash, cancellationToken).ConfigureAwait(false))
            {
                var backup = await writer.BackupAsync(item.CurrentFile!, BackupName.For(item.FileName, current.LastWriteTimeUtc), current.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
                if (backup.AlreadyThere)
                    log.Info(TextFormat.Format(Strings.Log_BackupAlreadyThere, name, backup.Path));
                else
                    log.Info(TextFormat.Format(Strings.Log_CurrentBackedUp, name, currentName, Path.GetFileName(backup.Path), Path.GetDirectoryName(backup.Path)));
            }

            await writer.ReplaceAsync(snapshot.Path, item.CurrentFile!, working.LastWriteTimeUtc, snapshot.Hash, cancellationToken).ConfigureAwait(false);
            var currentAfter = await FactsAsync(item.CurrentFile!, cancellationToken).ConfigureAwait(false);
            record.CurrentLastWriteUtc = currentAfter.Exists ? currentAfter.LastWriteTimeUtc : null;
            record.CurrentLength = currentAfter.Exists ? currentAfter.Length : null;
            saveState();
            log.Info(TextFormat.Format(Strings.Log_CurrentUpdated, name, item.CurrentFile));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Warning(TextFormat.Format(Strings.Log_CurrentNotUpdated, name, currentName, ReasonOf(ex)));
        }
    }

    /// <summary>The baseline of the file as it was before the upload.</summary>
    private sealed record Baseline(long? Length, DateTime? Time, string? Hash, long? CurrentLength, DateTime? CurrentTime);
}
