// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// Download of the managed folders (docs/rozbor_m3b.md, 6). It reads the server with shared access and writes only into
/// the managed folders on the PC – in the temporary mode on the NAS – through <see cref="WorkingWriter"/>, never to the
/// server (CLAUDE.md, rule 1). Without backups: a copy on the PC is overwritten only when it still matches its baseline
/// right before the write, a new file is only added (a file that appeared meanwhile is never replaced), nothing is
/// deleted, and a file deleted on the PC comes back only when the user checked it (rule 3).
/// </summary>
public sealed partial class ServerSyncService
{
    /// <summary>The window of the log shows at most this many problems of one managed folder; the rest goes only to log.txt (10).</summary>
    internal const int MaxFolderProblems = 10;

    /// <summary>During a managed folder state.json is saved at most this often (4.1); after each folder always.</summary>
    internal static readonly TimeSpan FolderSaveInterval = TimeSpan.FromSeconds(2);

    // ------------------------------------------------------------------ Preparation (6.1 and 6.2)

    /// <summary>
    /// What the download does with the files of one managed folder: new, changed and deleted on the PC (to return) can be
    /// chosen; a file the same on both sides without a baseline only gets it; the content of a file Not compared is read
    /// on both sides – the same content only gets the baseline, another one is a conflict. When the server or the working
    /// folders stop answering meanwhile, the rest is not read and nothing of the folder can be downloaded; what does not
    /// answer goes to <paramref name="silent"/>, and the next folders there are not even tried (M5). Only reads.
    /// </summary>
    private async Task<FolderDownloadItem> PlanFolderDownloadAsync(FolderCheckItem item, FolderCheckResult check, SilentRoots silent, CancellationToken cancellationToken)
    {
        if ((FolderBlocked(check) ?? (check.PcLink is { } link ? IsLinkSentence(link) : null) ?? silent.ReasonFor(item)) is { } blocked)
            return new FolderDownloadItem { Item = item, Check = check, Blocked = blocked };

        var files = new List<FolderDownloadFile>();
        var massChange = check.MassChangeOnServer;
        foreach (var file in check.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await PlanFolderFileAsync(item, check, file, massChange, cancellationToken).ConfigureAwait(false) is { } planned)
                    files.Add(planned);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                // Only this file, or does the server or the PC (the NAS) not answer any more? Then the content of the other
                // files is not read: each of them would only wait for its limit.
                if (await StoppedAnsweringAsync(item, silent).ConfigureAwait(false) is { } gone)
                    return new FolderDownloadItem { Item = item, Check = check, Blocked = gone };
                files.Add(BlockedFile(file, TextFormat.Format(Strings.Check_Error, ex.Message)));
            }
        }

        return new FolderDownloadItem
        {
            Item = item,
            Check = check,
            Files = files,
            PcFolderMissing = check.PcFolderMissing,
            DeletedOnServer = CountDeleted(check, FolderFileState.DeletedOnServer),
            MassChange = massChange,
        };
    }

    /// <summary>The files deleted on one side, for the log; never those that are not transferred – the other side does not miss them (CLAUDE.md, rule 11).</summary>
    private static int CountDeleted(FolderCheckResult check, FolderFileState deleted) =>
        check.Files.Count(file => file.Comparison == deleted && file.State != FolderFileState.NotTransferred);

    /// <summary>Why nothing of the folder can be downloaded or uploaded (unavailable, missing on the server, an error), or null.</summary>
    private static string? FolderBlocked(FolderCheckResult check)
    {
        var compared = check.ServerChecked
            && check.State is not (ManagedFolderState.WorkingFoldersUnavailable or ManagedFolderState.ServerUnavailable or ManagedFolderState.ServerFolderMissing or ManagedFolderState.Error);
        return compared ? null : new[] { check.Detail, check.LinkDetail, Strings.FolderWindow_NotChecked }.First(reason => reason.Length > 0);
    }

    private async Task<FolderDownloadFile?> PlanFolderFileAsync(FolderCheckItem item, FolderCheckResult check, FolderFileResult file, MassChange? massChange, CancellationToken cancellationToken)
    {
        // With a skipped item in its way on the server the file is only on the PC: nothing to download (docs/rozbor_m4b.md, 3).
        if (file.InTheWay is { Place: FolderPlace.Server })
            return null;
        if (file.State == FolderFileState.Error)
            return BlockedFile(file, file.Detail);

        // Never transferred (CLAUDE.md, rule 11): with its reason where there would be something to download.
        if (file.State == FolderFileState.NotTransferred)
        {
            return file.Comparison is FolderFileState.NewOnServer or FolderFileState.ChangedOnServer or FolderFileState.DeletedOnPc or FolderFileState.NotCompared or FolderFileState.Conflict
                ? BlockedFile(file, file.Detail)
                : null;
        }

        FolderDownloadAction action;
        switch (file.Comparison)
        {
            case FolderFileState.NewOnServer:
                action = FolderDownloadAction.New;
                break;
            case FolderFileState.ChangedOnServer:
                action = FolderDownloadAction.Changed;
                break;
            case FolderFileState.DeletedOnPc:
                action = FolderDownloadAction.Return;
                break;
            case FolderFileState.Unchanged when file.NeedsBaseline:
                return new FolderDownloadFile { File = file, Action = FolderDownloadAction.Baseline };
            case FolderFileState.NotCompared:
                return await CompareContentAsync(item, file, cancellationToken).ConfigureAwait(false);
            case FolderFileState.Conflict:
                return BlockedFile(file, file.Detail, conflict: true);
            default:
                // Unchanged with its baseline; new, changed or deleted on the server side of the PC: nothing to download.
                return null;
        }

        if (file.PcLock is { } pcLock)
            return BlockedFile(file, InUseOnPc(item, pcLock));

        return new FolderDownloadFile
        {
            File = file,
            Action = action,
            SelectedByDefault = action == FolderDownloadAction.New || (action == FolderDownloadAction.Changed && massChange is null),
            Note = file.ServerLock is { } serverLock ? WithAdvice(TextFormat.Format(Strings.Download_Item_ServerLocked, serverLock.Describe()), serverLock) : null,
            NewFolders = MissingFolders(file.RelativePath, check.PcFolders),
        };
    }

    /// <summary>
    /// A file Not compared (the same size, another time, 4.5): its content is read on both sides once. The same content
    /// only gets the baseline, another one is a conflict – nothing is overwritten (6.2). A content that cannot be read or
    /// does not come within the limit throws.
    /// </summary>
    private async Task<FolderDownloadFile> CompareContentAsync(FolderCheckItem item, FolderFileResult file, CancellationToken cancellationToken)
    {
        var serverHash = await HashForComparisonAsync(Path.Combine(item.ServerFolder!, file.RelativePath), file.Server?.Length ?? 0, cancellationToken).ConfigureAwait(false);
        var pcHash = await HashForComparisonAsync(Path.Combine(item.PcFolder!, file.RelativePath), file.Pc?.Length ?? 0, cancellationToken).ConfigureAwait(false);
        if (string.Equals(serverHash, pcHash, StringComparison.OrdinalIgnoreCase))
            return new FolderDownloadFile { File = file, Action = FolderDownloadAction.Baseline, Hash = serverHash };

        var onNas = item.WorkingFoldersOnNas;
        var sentence = file.HasBaseline
            ? onNas ? Strings.FolderFile_Conflict_OnNas : Strings.FolderFile_Conflict
            : onNas ? Strings.FolderFile_ConflictNoBaseline_OnNas : Strings.FolderFile_ConflictNoBaseline;
        return BlockedFile(file, sentence, conflict: true);
    }

    /// <summary>
    /// The SHA-256 of a whole file read with shared access, with a limit that grows with its size (at least 256 kB/s on
    /// top of the read limit): the content of a picture or a PDF over the VPN takes longer than one listing (rule 6).
    /// </summary>
    private Task<string> HashForComparisonAsync(string path, long length, CancellationToken cancellationToken)
    {
        var limit = ReadTimeout + TimeSpan.FromSeconds(length / 262_144.0);
        return FileOps.WithTimeoutAsync(() => Reader.ComputeHash(path), limit, cancellationToken);
    }

    private static FolderDownloadFile BlockedFile(FolderFileResult file, string reason, bool conflict = false) =>
        new() { File = file, Action = FolderDownloadAction.Blocked, Blocked = reason, IsConflict = conflict };

    private string InUseOnPc(FolderCheckItem item, LockInfo pcLock) =>
        WithAdvice(TextFormat.Format(item.WorkingFoldersOnNas ? Strings.Download_Folder_InUseOnPc_OnNas : Strings.Download_Folder_InUseOnPc, pcLock.Describe()), pcLock);

    /// <summary>The folders above the file that are not among <paramref name="existing"/>, from the top ("Sklep 2027", "Sklep 2027\Román").</summary>
    internal static IReadOnlyList<string> MissingFolders(string relativePath, IReadOnlySet<string> existing)
    {
        var folder = Path.GetDirectoryName(relativePath);
        if (string.IsNullOrEmpty(folder))
            return [];

        var chain = new List<string>();
        for (var path = folder; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
        {
            if (existing.Contains(path))
                break;
            chain.Add(path);
        }
        chain.Reverse();
        return chain;
    }

    // ------------------------------------------------------------------ Download (6.3)

    /// <summary>
    /// Downloads the chosen files of one managed folder file by file; the files that could not be chosen and the files
    /// deleted on one side are reported. A mass change the user did not confirm is left out, whatever chose it (CLAUDE.md,
    /// rule 12). When the server or the working folders do not answer, the folder or the rest of it goes to
    /// <paramref name="outage"/>. state.json is saved at most every 2 s, after a file that was not copied and after the
    /// folder. Returns the number of the last file of the operation for the progress.
    /// </summary>
    private async Task<int> DownloadFolderAsync(FolderDownloadChoice choice, int number, SyncStateData state, WriteSettings writes, AppLog log, Action saveState, FolderOutage outage, OperationSummary summary, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var folder = choice.Folder;
        var item = folder.Item;
        var report = new FolderReport(item, log, upload: false);
        var chosen = choice.Files.Where(file => file.Action != FolderDownloadAction.Blocked).ToList();
        if (choice is { MassChange: not null, MassChangeConfirmed: false })
        {
            var leftOut = chosen.RemoveAll(file => file.Action == FolderDownloadAction.Changed);
            report.NotConfirmed(leftOut);
            number += leftOut;
        }

        var folderState = state.GetFolder(item.Folder.Id);
        var changed = false;
        var lastSave = Clock.GetUtcNow();

        try
        {
            // The roots answer – once per folder; then every read and copy has its own limit.
            if (await UnavailableAsync(item, NewRound(ProbeTimeout), outage).ConfigureAwait(false) is { } unavailable)
            {
                outage.LeaveOut(item.Name, unavailable, LeftFrom(0));
                return number + chosen.Count;
            }

            var writer = new WorkingWriter(item, log, writes);
            for (var index = 0; index < chosen.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = chosen[index];
                progress?.Report(new OperationProgress(++number, OperationPhase.Working, item.Name));
                FolderOutcome outcome;
                try
                {
                    outcome = file.Action == FolderDownloadAction.Baseline
                        ? await SaveFolderBaselineAsync(item, file.File, file.Hash, folderState, OperationPoint.FolderDownloadBaseline, cancellationToken).ConfigureAwait(false)
                        : await DownloadFolderFileAsync(item, file, folderState, writer, report, cancellationToken).ConfigureAwait(false);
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
            // transferred: the check has reported it, and otherwise every download would.
            foreach (var file in folder.Files.Where(file => file.Action == FolderDownloadAction.Blocked && !file.NotTransferred))
                report.Add(file.RelativePath, FolderPart.New, FolderOutcome.Skipped(BlockedReasonForLog(item, file.IsConflict, file.Blocked)));

            // A file missing on both sides loses its baseline (4.1).
            foreach (var path in folder.Check.GoneFrom(folderState.Files.Keys))
            {
                folderState.Files.Remove(path);
                changed = true;
            }

            if (report.Transferred + report.Baselines > 0)
            {
                folderState.LastDownloadUtc = Clock.GetUtcNow().UtcDateTime;
                changed = true;
            }

            var notReturned = folder.Count(FolderDownloadAction.Return) - choice.Files.Count(file => file.Action == FolderDownloadAction.Return);
            report.Deleted(folder.DeletedOnServer, notReturned);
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
            var copies = chosen.Skip(index).Count(file => file.Action != FolderDownloadAction.Baseline);
            return copies > 0 ? copies : chosen.Count - index;
        }
    }

    /// <summary>One new, changed or returned file of a managed folder, steps 1–6 of 6.3; the copy on the PC changes only by the rename.</summary>
    private async Task<FolderOutcome> DownloadFolderFileAsync(FolderCheckItem item, FolderDownloadFile file, FolderSyncState folderState, WorkingWriter writer, FolderReport report, CancellationToken cancellationToken)
    {
        var source = Path.Combine(item.ServerFolder!, file.RelativePath);
        var target = Path.Combine(item.PcFolder!, file.RelativePath);
        var overwrite = file.Action == FolderDownloadAction.Changed;
        var baseline = folderState.Find(file.RelativePath);
        writer.EnsureTransferred(target);

        // 1. The missing folders on the PC, only under the root folder of the group and never through a link there.
        Checkpoint?.Invoke(OperationPoint.FolderDownloadFolders, target);
        await writer.CreateFoldersAsync(Path.GetDirectoryName(target)!, report.Created, cancellationToken).ConfigureAwait(false);

        // 2. Right before the write: the copy on the PC is not open, a changed one still matches its baseline, a new one is not there.
        Checkpoint?.Invoke(OperationPoint.FolderDownloadRecheck, target);
        if (await PcCopyBlocksAsync(item, file, target, baseline, cancellationToken).ConfigureAwait(false) is { } reason)
            return FolderOutcome.Skipped(reason);

        // 3. The file on the server into a temporary file next to the target, with the time from the server; the facts
        //    read through the open file before and after must be the same.
        Checkpoint?.Invoke(OperationPoint.FolderDownloadReadServer, source);
        var before = await FactsAsync(source, cancellationToken).ConfigureAwait(false);
        if (!before.Exists)
            return FolderOutcome.Skipped(Strings.Reason_FileDisappeared);

        WrittenTemp? temporary = null;
        try
        {
            temporary = await writer.WriteTempAsync(source, target, before.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
            Checkpoint?.Invoke(OperationPoint.FolderDownloadServerRead, temporary.Path);
            var after = await FactsAsync(source, cancellationToken).ConfigureAwait(false);
            if (!SameFacts(before, after) || temporary.Length != before.Length)
                return FolderOutcome.Skipped(Strings.Reason_ChangedWhileReading);

            // 4. The temporary file read back.
            Checkpoint?.Invoke(OperationPoint.FolderDownloadVerify, temporary.Path);
            await writer.VerifyAsync(temporary, cancellationToken).ConfigureAwait(false);

            // 5. A changed copy is checked once more right before the rename (the copy may have been saved while the
            //    file was read from the server); a new file is renamed without an overwrite, so it needs no second look.
            if (overwrite)
            {
                Checkpoint?.Invoke(OperationPoint.FolderDownloadFinalCheck, target);
                if (await PcCopyBlocksAsync(item, file, target, baseline, cancellationToken).ConfigureAwait(false) is { } late)
                    return FolderOutcome.Skipped(late);
            }

            Checkpoint?.Invoke(OperationPoint.FolderDownloadRename, target);
            try
            {
                await writer.CommitAsync(temporary, target, overwrite, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex) when (!overwrite && AlreadyExists(ex))
            {
                return FolderOutcome.Skipped(item.WorkingFoldersOnNas ? Strings.Reason_AppearedOnPc_OnNas : Strings.Reason_AppearedOnPc);
            }
            catch (Exception ex) when (WorkingWriter.IsInUse(ex))
            {
                return FolderOutcome.Skipped(item.WorkingFoldersOnNas ? Strings.Reason_PcCopyInUse_OnNas : Strings.Reason_PcCopyInUse);
            }

            var hash = temporary.Hash;
            temporary = null;

            // 6. The baseline: the facts of the copy read back, the facts and the SHA-256 from the server.
            Checkpoint?.Invoke(OperationPoint.FolderDownloadBaseline, target);
            var written = await TryFactsAsync(target, cancellationToken).ConfigureAwait(false);
            folderState.Files[file.RelativePath] = new FolderFileBaseline
            {
                ServerLastWriteUtc = before.LastWriteTimeUtc,
                ServerLength = before.Length,
                PcLastWriteUtc = written is { Exists: true } read ? read.LastWriteTimeUtc : before.LastWriteTimeUtc,
                PcLength = written is { Exists: true } length ? length.Length : before.Length,
                Hash = hash,
            };

            report.FileOnly(LogLevel.Success, TextFormat.Format(Strings.Log_FolderFileDownloaded, item.Name, file.RelativePath, target));
            return FolderOutcome.Done();
        }
        finally
        {
            writer.Discard(temporary);
        }
    }

    /// <summary>
    /// The check of the copy on the PC right before the write (6.3, step 2): not open; a new or returned file is not there
    /// (it appeared meanwhile – never replaced); a changed one still matches its baseline – by its size and time, otherwise
    /// by its SHA-256 – and is not deleted (deleted, it comes back only when the user checks it). The reason, or null.
    /// </summary>
    private async Task<string?> PcCopyBlocksAsync(FolderCheckItem item, FolderDownloadFile file, string target, FolderFileBaseline? baseline, CancellationToken cancellationToken)
    {
        var onNas = item.WorkingFoldersOnNas;
        if (await LockAsync(target, cancellationToken).ConfigureAwait(false) is { } pcLock)
            return InUseOnPc(item, pcLock);

        var copy = await FactsAsync(target, cancellationToken).ConfigureAwait(false);
        if (file.Action != FolderDownloadAction.Changed)
            return copy.Exists ? onNas ? Strings.Reason_AppearedOnPc_OnNas : Strings.Reason_AppearedOnPc : null;

        if (copy.Exists && baseline is { IsComplete: true } && await MatchesPcBaselineAsync(target, copy, baseline, cancellationToken).ConfigureAwait(false))
            return null;
        return onNas ? Strings.Reason_PcCopyChanged_OnNas : Strings.Reason_PcCopyChanged;
    }

    private async Task<bool> MatchesPcBaselineAsync(string path, FileFacts copy, FolderFileBaseline baseline, CancellationToken cancellationToken)
    {
        if (copy.Length == baseline.PcLength && FileOps.TimesEqual(copy.LastWriteTimeUtc, baseline.PcLastWriteUtc!.Value))
            return true;

        // Saved again with the same content (another time): still the version of the baseline.
        var hash = await FileOps.WithTimeoutAsync(() => Reader.ComputeHash(path), ReadTimeout, cancellationToken).ConfigureAwait(false);
        return string.Equals(hash, baseline.Hash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Only the baseline of a file the same on both sides (4.5), in the download and the upload: the SHA-256 of the copy
    /// on the PC – the server is not read –, the facts of the server from the listing of the preparation. The copy must
    /// still be as the preparation saw it; for a file Not compared also with the content compared then.
    /// </summary>
    private async Task<FolderOutcome> SaveFolderBaselineAsync(FolderCheckItem item, FolderFileResult file, string? comparedHash, FolderSyncState folderState, OperationPoint point, CancellationToken cancellationToken)
    {
        var onNas = item.WorkingFoldersOnNas;
        var path = Path.Combine(item.PcFolder!, file.RelativePath);
        var listed = file.Pc;
        var server = file.Server;
        if (listed is null || server is null)
            return FolderOutcome.Skipped(onNas ? Strings.Reason_PcCopyChanged_OnNas : Strings.Reason_PcCopyChanged);

        Checkpoint?.Invoke(point, path);
        var before = await FactsAsync(path, cancellationToken).ConfigureAwait(false);
        if (!before.Exists || before.Length != listed.Length || !FileOps.TimesEqual(before.LastWriteTimeUtc, listed.LastWriteTimeUtc))
            return FolderOutcome.Skipped(onNas ? Strings.Reason_PcCopyChanged_OnNas : Strings.Reason_PcCopyChanged);

        var hash = await FileOps.WithTimeoutAsync(() => Reader.ComputeHash(path), ReadTimeout, cancellationToken).ConfigureAwait(false);
        var after = await FactsAsync(path, cancellationToken).ConfigureAwait(false);
        if (!SameFacts(before, after))
            return FolderOutcome.Skipped(onNas ? Strings.Reason_PcCopyChangedWhileReading_OnNas : Strings.Reason_PcCopyChangedWhileReading);
        if (comparedHash is { } compared && !string.Equals(hash, compared, StringComparison.OrdinalIgnoreCase))
            return FolderOutcome.Skipped(onNas ? Strings.Reason_PcCopyChanged_OnNas : Strings.Reason_PcCopyChanged);

        folderState.Files[file.RelativePath] = new FolderFileBaseline
        {
            ServerLastWriteUtc = server.LastWriteTimeUtc,
            ServerLength = server.Length,
            PcLastWriteUtc = before.LastWriteTimeUtc,
            PcLength = before.Length,
            Hash = hash,
        };
        return FolderOutcome.Baseline();
    }

    private static FolderPart PartOf(FolderDownloadAction action) => action switch
    {
        FolderDownloadAction.Changed => FolderPart.Changed,
        FolderDownloadAction.Return => FolderPart.Returned,
        _ => FolderPart.New,
    };

    /// <summary>The reason of a file that could not be chosen, for the log: a conflict briefly, otherwise the sentence of the window.</summary>
    private static string BlockedReasonForLog(FolderCheckItem item, bool isConflict, string? blocked) =>
        isConflict
            ? item.WorkingFoldersOnNas ? Strings.Reason_Conflict_OnNas : Strings.Reason_Conflict
            : blocked ?? string.Empty;

    /// <summary>The facts of a copy read back after the rename; null when they could not be read in time (the known values are used).</summary>
    private async Task<FileFacts?> TryFactsAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await FactsAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A rename without an overwrite failed because the target is there (ERROR_FILE_EXISTS, ERROR_ALREADY_EXISTS).</summary>
    internal static bool AlreadyExists(IOException error) => (error.HResult & 0xFFFF) is 80 or 183;
}
