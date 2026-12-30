// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// Upload of the managed folders (docs/rozbor_m3b.md, 7 and 8) – a part of the only code that writes to the company server
/// (CLAUDE.md, rule 1), after the user confirmed the window that showed all its writes. Without backups (rule 2): a new
/// file is created by the rename of a verified temporary file without an overwrite, so a file of a colleague of the same
/// name is never replaced; a changed one replaces the file on the server only when it still matches its baseline right
/// before the write. Only the subfolders the window showed are created; nothing is deleted or moved – only the own
/// temporary files after an error.
/// </summary>
public sealed partial class ServerSyncService
{
    // ------------------------------------------------------------------ Preparation (7.1 and 7.2)

    /// <summary>
    /// What the upload does with the files of one managed folder, or null when the folder has nothing to upload: new and
    /// changed on the PC are checked, deleted on the server can be returned, the same on both sides without a baseline only
    /// gets it; a conflict, an open file, a file that is never transferred and an error cannot be uploaded. Reads nothing
    /// more than the check (7.2), only the marks of the files that can be chosen.
    /// </summary>
    private async Task<FolderUploadItem?> PlanFolderUploadAsync(FolderCheckItem item, FolderCheckResult check, HashSet<string> silent, CancellationToken cancellationToken)
    {
        if (check.State == ManagedFolderState.ServerFolderMissing && !check.MainFolderMissing)
            return new FolderUploadItem { Item = item, Check = check, Blocked = Strings.Upload_Folder_Missing };
        if (FolderBlocked(check) is { } blocked)
            return new FolderUploadItem { Item = item, Check = check, Blocked = blocked };

        var massChange = check.MassChangeOnPc;
        var files = new List<FolderUploadFile>();
        foreach (var file in check.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await PlanFolderUploadFileAsync(item, check, file, massChange, silent, cancellationToken).ConfigureAwait(false) is { } planned)
                files.Add(planned);
        }

        var folder = new FolderUploadItem
        {
            Item = item,
            Check = check,
            Files = files,
            DeletedOnPc = CountDeleted(check, FolderFileState.DeletedOnPc),
            MassChange = massChange,
        };

        // Only baselines or nothing at all: the folder is not shown.
        if (!folder.HasWork && folder.Count(FolderUploadAction.Blocked) == 0)
            return null;

        // Nothing is written through a link in place of the folder on the server (CLAUDE.md, rule 10).
        return check.ServerLink is { } link && folder.OpensWindow ? new FolderUploadItem { Item = item, Check = check, Blocked = IsLinkSentence(link) } : folder;
    }

    private async Task<FolderUploadFile?> PlanFolderUploadFileAsync(FolderCheckItem item, FolderCheckResult check, FolderFileResult file, MassChange? massChange, HashSet<string> silent, CancellationToken cancellationToken)
    {
        // With a skipped item in its way on the PC the file is only on the server: nothing to upload (docs/rozbor_m4b.md, 3).
        if (file.InTheWay is { Place: FolderPlace.Pc })
            return null;

        var target = Path.Combine(item.ServerFolder!, file.RelativePath);
        if (file.State == FolderFileState.Error)
            return BlockedUpload(file, target, file.Detail);

        // Never transferred (CLAUDE.md, rule 11): with its reason where there would be something to upload.
        if (file.State == FolderFileState.NotTransferred)
        {
            return file.Comparison is FolderFileState.NewOnPc or FolderFileState.ChangedOnPc or FolderFileState.DeletedOnServer or FolderFileState.Conflict
                ? BlockedUpload(file, target, file.Detail)
                : null;
        }

        FolderUploadAction action;
        switch (file.Comparison)
        {
            case FolderFileState.NewOnPc:
                action = FolderUploadAction.New;
                break;
            case FolderFileState.ChangedOnPc:
                action = FolderUploadAction.Changed;
                break;
            case FolderFileState.DeletedOnServer:
                action = FolderUploadAction.Return;
                break;
            case FolderFileState.Unchanged when file.NeedsBaseline:
                return new FolderUploadFile { File = file, Action = FolderUploadAction.Baseline, Target = target };
            case FolderFileState.Conflict:
                return BlockedUpload(file, target, file.Detail, conflict: true);
            default:
                // Unchanged with its baseline; Not compared (only the download compares the content, 6.2); new, changed
                // or deleted on the server, deleted on the PC: nothing to upload.
                return null;
        }

        if (file.ServerLock is { } serverLock)
            return BlockedUpload(file, target, WithAdvice(TextFormat.Format(Strings.Upload_Blocked_ServerLocked, serverLock.Describe()), serverLock));
        if (file.PcLock is { } pcLock)
            return BlockedUpload(file, target, OpenOnPc(item, pcLock));

        var notes = new List<string>();
        if (action == FolderUploadAction.Changed && file.Pc is { } pc)
            notes.Add(TextFormat.Format(item.WorkingFoldersOnNas ? Strings.Upload_Folder_SavedOnPc_OnNas : Strings.Upload_Folder_SavedOnPc, LocalTime(pc.LastWriteTimeUtc)));
        if (await IsFromInternetAsync(Path.Combine(item.PcFolder!, file.RelativePath), silent, cancellationToken).ConfigureAwait(false))
            notes.Add(Strings.Upload_FromInternet);

        return new FolderUploadFile
        {
            File = file,
            Action = action,
            SelectedByDefault = action == FolderUploadAction.New || (action == FolderUploadAction.Changed && massChange is null),
            Target = target,
            Note = notes.Count > 0 ? string.Join("; ", notes) : null,
            NewFolders = MissingFolders(file.RelativePath, check.ServerFolders),
        };
    }

    private static FolderUploadFile BlockedUpload(FolderFileResult file, string target, string reason, bool conflict = false) =>
        new() { File = file, Action = FolderUploadAction.Blocked, Target = target, Blocked = reason, IsConflict = conflict };

    private string OpenOnPc(FolderCheckItem item, LockInfo pcLock) =>
        WithAdvice(TextFormat.Format(item.WorkingFoldersOnNas ? Strings.Upload_Folder_InUseOnPc_OnNas : Strings.Upload_Folder_InUseOnPc, pcLock.Describe()), pcLock);

    // ------------------------------------------------------------------ Upload (7.3)

    /// <summary>
    /// Uploads the chosen files of one managed folder file by file (7.3); the files that could not be chosen and the files
    /// deleted on one side are reported. A mass change the user did not confirm is left out, whatever chose it (CLAUDE.md,
    /// rule 12). When the server or the working folders do not answer, the folder or the rest of it goes to
    /// <paramref name="outage"/>. state.json is saved at most every 2 s, after a file that was not copied and after the
    /// folder. Returns the number of the last file of the operation for the progress.
    /// </summary>
    private async Task<int> UploadFolderAsync(FolderUploadChoice choice, int number, DateTime preparedAtUtc, SyncStateData state, WriteSettings writes, AppLog log, Action saveState, FolderOutage outage, OperationSummary summary, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var folder = choice.Folder;
        var item = folder.Item;
        var report = new FolderReport(item, log, upload: true);
        var chosen = choice.Files.Where(file => file.Action != FolderUploadAction.Blocked).ToList();
        if (choice is { MassChange: not null, MassChangeConfirmed: false })
        {
            var leftOut = chosen.RemoveAll(file => file.Action == FolderUploadAction.Changed);
            report.NotConfirmed(leftOut);
            number += leftOut;
        }

        var folderState = state.GetFolder(item.Folder.Id);
        var changed = false;
        var lastSave = Clock.GetUtcNow();

        try
        {
            // The roots answer and the managed folder is on the server – it is never created there (rule 2).
            var probe = NewRound(ProbeTimeout);
            var unavailable = await UnavailableAsync(item, probe, outage).ConfigureAwait(false);
            if (unavailable is null && chosen.Any(file => file.Action != FolderUploadAction.Baseline))
            {
                switch (await probe.ProbeAsync(item.ServerFolder!).ConfigureAwait(false))
                {
                    case DirectoryState.Missing:
                        report.Unavailable(Strings.Upload_Folder_Missing, chosen.Count);
                        return number + chosen.Count;
                    case DirectoryState.Unavailable:
                        // Its root answered a moment ago: only this folder is left out, the next one asks again.
                        unavailable = ServerUnavailable();
                        break;
                }
            }

            if (unavailable is not null)
            {
                outage.LeaveOut(item.Name, unavailable, LeftFrom(0));
                return number + chosen.Count;
            }

            // Step 0: the check right before the write comes at least 10 s after the listings of the preparation (8).
            if (chosen.Any(file => file.Action != FolderUploadAction.Baseline))
                await WaitForFinalCheckGapAsync(preparedAtUtc, number + 1, item.Name, progress, cancellationToken).ConfigureAwait(false);

            var writer = new ServerFolderWriter(item, log, writes);
            for (var index = 0; index < chosen.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = chosen[index];
                progress?.Report(new OperationProgress(++number, OperationPhase.Working, item.Name));
                FolderOutcome outcome;
                try
                {
                    outcome = file.Action == FolderUploadAction.Baseline
                        ? await SaveFolderBaselineAsync(item, file.File, comparedHash: null, folderState, OperationPoint.FolderUploadBaseline, cancellationToken).ConfigureAwait(false)
                        : await UploadFolderFileAsync(item, file, folderState, writer, report, cancellationToken).ConfigureAwait(false);
                }
                catch (RefusedWriteException ex)
                {
                    outcome = FolderOutcome.Refused(ex.Message);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    outcome = FolderOutcome.Failed(ReasonOf(ex));
                }

                changed |= outcome.ChangedState;
                if (changed && (outcome.MayBeOutage || Clock.GetUtcNow() - lastSave >= FolderSaveInterval))
                    SaveNow();

                // Only this file, or does the server or the PC (the NAS) not answer any more? Then the rest of the folder
                // is left out: it would only wait, each file for its limit.
                if (outcome.MayBeOutage && await StoppedAnsweringAsync(item, outage).ConfigureAwait(false) is { } gone)
                {
                    report.StoppedAt(file.RelativePath, outcome);
                    outage.LeaveOut(item.Name, gone, LeftFrom(index));
                    number += chosen.Count - index - 1;
                    break;
                }

                report.Add(file.RelativePath, PartOf(file.Action), outcome);
            }

            // What could not be chosen in the window is reported as skipped, with its reason (10) – except what is never
            // transferred: the check has reported it, and otherwise every upload would.
            foreach (var file in folder.Files.Where(file => file.Action == FolderUploadAction.Blocked && !file.NotTransferred))
                report.Add(file.RelativePath, FolderPart.New, FolderOutcome.Skipped(BlockedReasonForLog(item, file.IsConflict, file.Blocked)));

            // A file missing on both sides loses its baseline (4.1).
            foreach (var path in folder.Check.GoneFrom(folderState.Files.Keys))
            {
                folderState.Files.Remove(path);
                changed = true;
            }

            if (report.Transferred + report.Baselines > 0)
            {
                folderState.LastUploadUtc = Clock.GetUtcNow().UtcDateTime;
                changed = true;
            }

            var notReturned = folder.Count(FolderUploadAction.Return) - choice.Files.Count(file => file.Action == FolderUploadAction.Return);
            report.Deleted(notReturned, folder.DeletedOnPc);
            return number;
        }
        finally
        {
            if (changed)
                saveState();
            report.Write(summary);
        }

        void SaveNow()
        {
            saveState();
            changed = false;
            lastSave = Clock.GetUtcNow();
        }

        // The files to be copied from this one on, as the window offered them – without those that would only get their
        // baseline, unless nothing else is left.
        int LeftFrom(int index)
        {
            var copies = chosen.Skip(index).Count(file => file.Action != FolderUploadAction.Baseline);
            return copies > 0 ? copies : chosen.Count - index;
        }
    }

    /// <summary>One new, changed or returned file of a managed folder, steps 1–6 of 7.3; the file on the server changes only by the rename.</summary>
    private async Task<FolderOutcome> UploadFolderFileAsync(FolderCheckItem item, FolderUploadFile file, FolderSyncState folderState, ServerFolderWriter writer, FolderReport report, CancellationToken cancellationToken)
    {
        var onNas = item.WorkingFoldersOnNas;
        var source = Path.Combine(item.PcFolder!, file.RelativePath);
        var target = Path.Combine(writer.Folder, file.RelativePath);
        var overwrite = file.Action == FolderUploadAction.Changed;
        var baseline = folderState.Find(file.RelativePath);
        writer.EnsureTransferred(target);

        // Before step 1: the copy on the PC is not open and is still there – otherwise nothing is written, not even a folder.
        Checkpoint?.Invoke(OperationPoint.FolderUploadRecheck, source);
        if (await LockAsync(source, cancellationToken).ConfigureAwait(false) is { } openLock)
            return FolderOutcome.Skipped(OpenOnPc(item, openLock));
        if (!(await FactsAsync(source, cancellationToken).ConfigureAwait(false)).Exists)
            return FolderOutcome.Skipped(onNas ? Strings.Reason_PcCopyMissing_OnNas : Strings.Reason_PcCopyMissing);

        // 1. The missing subfolders on the server the window showed, one level at a time; never the managed or the main
        //    folder, never through a link.
        Checkpoint?.Invoke(OperationPoint.FolderUploadFolders, target);
        foreach (var relative in file.NewFolders)
        {
            var path = Path.Combine(writer.Folder, relative);
            try
            {
                await writer.CreateSubfolderAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex) when (PathNotFound(ex))
            {
                return FolderOutcome.Skipped(TextFormat.Format(Strings.Reason_ServerFolderMissing, Path.GetDirectoryName(path)));
            }
        }

        // 2. The copy on the PC – not open, still there – into a temporary file next to the target with its time; the
        //    facts of the copy before and after the read must be the same.
        Checkpoint?.Invoke(OperationPoint.FolderUploadReadPc, source);
        if (await LockAsync(source, cancellationToken).ConfigureAwait(false) is { } pcLock)
            return FolderOutcome.Skipped(OpenOnPc(item, pcLock));
        var before = await FactsAsync(source, cancellationToken).ConfigureAwait(false);
        if (!before.Exists)
            return FolderOutcome.Skipped(onNas ? Strings.Reason_PcCopyMissing_OnNas : Strings.Reason_PcCopyMissing);

        WrittenTemp? temporary = null;
        try
        {
            try
            {
                temporary = await writer.WriteTempAsync(source, target, before.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException)
            {
                // A folder on the way that was there in the preparation is gone: it is not created (the window did not show it).
                var parent = Path.GetDirectoryName(target)!;
                if (await NewRound(ProbeTimeout).ProbeAsync(parent).ConfigureAwait(false) == DirectoryState.Missing)
                    return FolderOutcome.Skipped(TextFormat.Format(Strings.Reason_ServerFolderMissing, parent));
                throw;
            }

            Checkpoint?.Invoke(OperationPoint.FolderUploadPcRead, temporary.Path);
            var after = await FactsAsync(source, cancellationToken).ConfigureAwait(false);
            if (!SameFacts(before, after) || temporary.Length != before.Length)
                return FolderOutcome.Skipped(onNas ? Strings.Reason_PcCopyChangedWhileReading_OnNas : Strings.Reason_PcCopyChangedWhileReading);

            // 3. The temporary file read back from the server.
            Checkpoint?.Invoke(OperationPoint.FolderUploadVerify, temporary.Path);
            await writer.VerifyAsync(temporary, cancellationToken).ConfigureAwait(false);

            // 4.–5. The check right before the write and the rename – a new file without an overwrite, a changed one with
            //       it; tried again when another program holds the target, each time after the check.
            for (var attempt = 1; ; attempt++)
            {
                Checkpoint?.Invoke(OperationPoint.FolderUploadFinalCheck, target);
                if (await FolderFinalCheckAsync(item, file, target, temporary, baseline, cancellationToken).ConfigureAwait(false) is { } problem)
                    return FolderOutcome.Skipped(problem);

                Checkpoint?.Invoke(OperationPoint.FolderUploadRename, target);
                try
                {
                    await writer.CommitAsync(temporary, target, overwrite, cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (ex is (IOException and not RefusedWriteException) or UnauthorizedAccessException)
                {
                    // When the connection broke, the server may have renamed anyway.
                    if (await RenameHappenedAsync(target, temporary, before, cancellationToken).ConfigureAwait(false))
                        break;

                    if (WorkingWriter.IsInUse(ex) && attempt < RenameAttempts)
                    {
                        await Task.Delay(RenamePause, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (!overwrite && (await FactsAsync(target, cancellationToken).ConfigureAwait(false)).Exists)
                        return FolderOutcome.Skipped(Strings.Reason_AppearedOnServer);
                    if (WorkingWriter.IsInUse(ex))
                        return FolderOutcome.Skipped(Strings.Reason_TargetInUse);
                    throw;
                }
            }

            var hash = temporary.Hash;
            var length = temporary.Length;
            temporary = null;

            // 6. The baseline: the facts of the file on the server read back, the facts and the SHA-256 of the copy on the PC.
            Checkpoint?.Invoke(OperationPoint.FolderUploadBaseline, target);
            var written = await TryFactsAsync(target, cancellationToken).ConfigureAwait(false);
            folderState.Files[file.RelativePath] = new FolderFileBaseline
            {
                ServerLastWriteUtc = written is { Exists: true } read ? read.LastWriteTimeUtc : before.LastWriteTimeUtc,
                ServerLength = written is { Exists: true } server ? server.Length : length,
                PcLastWriteUtc = before.LastWriteTimeUtc,
                PcLength = before.Length,
                Hash = hash,
            };

            report.FileOnly(LogLevel.Success, TextFormat.Format(Strings.Log_FolderFileUploaded, item.Name, file.RelativePath, target, overwrite ? Strings.Log_FolderFile_Overwritten : Strings.Log_FolderFile_New));
            return FolderOutcome.Done();
        }
        finally
        {
            writer.TryDelete(temporary);
        }
    }

    /// <summary>
    /// The check right before the write on the server (8), or null when the file may be written now: the server answers,
    /// the temporary file is whole, the target is not open (its lock by name), a new or returned file is still not there
    /// and a changed one is still the version of its baseline (size and time read through an open handle). The target
    /// comes last: after it there is only the look for links and the rename.
    /// </summary>
    private async Task<string?> FolderFinalCheckAsync(FolderCheckItem item, FolderUploadFile file, string target, WrittenTemp temporary, FolderFileBaseline? baseline, CancellationToken cancellationToken)
    {
        if (!await NewRound(ProbeTimeout).IsRootReachableAsync(item.ServerFolder!).ConfigureAwait(false))
            return ServerUnavailable();
        var check = await FactsAsync(temporary.Path, cancellationToken).ConfigureAwait(false);
        if (!check.Exists || check.Length != temporary.Length)
            return Strings.Reason_HashMismatch;
        if (await LockAsync(target, cancellationToken).ConfigureAwait(false) is { } serverLock)
            return WithAdvice(TextFormat.Format(Strings.Check_ServerLocked, serverLock.Describe()), serverLock);

        var server = await FactsAsync(target, cancellationToken).ConfigureAwait(false);
        if (file.Action != FolderUploadAction.Changed)
            return server.Exists ? Strings.Reason_AppearedOnServer : null;
        if (!server.Exists)
            return Strings.Reason_FileDisappeared;
        return MatchesBaseline(server, baseline?.ServerLength, baseline?.ServerLastWriteUtc)
            ? null
            : TextFormat.Format(Strings.Reason_ServerChangedMeanwhile, LocalTime(server.LastWriteTimeUtc));
    }

    /// <summary>Step 0 of 7.3: the check right before the write comes at least <see cref="FinalCheckGap"/> after the listings of the preparation – once per operation (8).</summary>
    private async Task WaitForFinalCheckGapAsync(DateTime preparedAtUtc, int number, string folder, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var wait = preparedAtUtc + FinalCheckGap - Clock.GetUtcNow().UtcDateTime;
        if (wait <= TimeSpan.Zero)
            return;

        progress?.Report(new OperationProgress(number, OperationPhase.FinalCheck, folder));
        await Task.Delay(wait, Clock, cancellationToken).ConfigureAwait(false);
    }

    private static FolderPart PartOf(FolderUploadAction action) => action switch
    {
        FolderUploadAction.Changed => FolderPart.Changed,
        FolderUploadAction.Return => FolderPart.Returned,
        _ => FolderPart.New,
    };

    /// <summary>A folder on the way is missing (ERROR_PATH_NOT_FOUND): Windows refused to create the folder below it.</summary>
    private static bool PathNotFound(IOException error) => (error.HResult & 0xFFFF) is 3;
}
