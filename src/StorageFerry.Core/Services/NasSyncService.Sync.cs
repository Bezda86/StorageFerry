// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The synchronization itself (docs/rozbor_m4.md, 3.1): the comparison, the check of the root folders before the first
/// write, then group by group the copies in Working, the ones in Current, the missing backups and the managed folders.
/// Every write goes through <see cref="NasWriter"/>; the copies on the PC are only read (CLAUDE.md, rule 5).
/// </summary>
public sealed partial class NasSyncService
{
    /// <summary>
    /// The whole synchronization of every group with a root folder on the NAS. It never throws because of a file or a NAS:
    /// the log says what was not copied and the next synchronization copies it. The state of a copy is saved right after
    /// it; the end of the synchronization only when every NAS answered until the end. Only one operation may run at a time
    /// (rule 7) – the caller sees to it. Nothing of it runs on the thread of the window (rule 6). A managed folder with a mass
    /// change is left out as a whole until the user confirms it (rule 12).
    /// </summary>
    /// <param name="settings">The settings with the groups.</param>
    /// <param name="state">The state of the copies on the NAS and the baselines of the managed folders.</param>
    /// <param name="drives">Drives of Windows for the check of the root folders before the first write.</param>
    /// <param name="log">The log of the window and log.txt.</param>
    /// <param name="saveState">Saves state.json.</param>
    /// <param name="trigger">What started it; only <see cref="NasSyncTrigger.Manual"/> asks about a mass change.</param>
    /// <param name="progress">Which file or folder is compared or copied.</param>
    /// <param name="confirmMassChange">Asks the user about one managed folder before the first write; true = overwrite. Without it nothing is confirmed.</param>
    /// <param name="cancellationToken">Ends the synchronization.</param>
    public Task<NasSyncResult> SyncAsync(
        AppSettings settings,
        SyncStateData state,
        IDriveLookup drives,
        AppLog log,
        Action saveState,
        NasSyncTrigger trigger,
        IProgress<NasSyncProgress>? progress = null,
        Func<NasMassChange, Task<bool>>? confirmMassChange = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(drives);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(saveState);

        return Task.Run(() => RunAsync(settings, state, drives, log, saveState, trigger, progress, confirmMassChange, cancellationToken), cancellationToken);
    }

    private async Task<NasSyncResult> RunAsync(AppSettings settings, SyncStateData stateData, IDriveLookup drives, AppLog log, Action saveState, NasSyncTrigger trigger, IProgress<NasSyncProgress>? progress, Func<NasMassChange, Task<bool>>? confirmMassChange, CancellationToken cancellationToken)
    {
        var state = stateData.Nas;
        var groups = NasGroup.Of(settings);
        if (groups.Count == 0)
            return new NasSyncResult { Outcome = NasSyncOutcome.NotUsed };

        // Settings the window Settings would refuse, from a damaged settings.json or one edited by hand: nothing is even
        // compared (docs/bezpecnost.md, finding 9).
        var report = new NasReport(log, trigger, _shown);
        var invalid = settings.ValidateLoaded();
        if (invalid.Count > 0)
        {
            report.NotStarted(invalid);
            return new NasSyncResult { Outcome = NasSyncOutcome.NotStarted, Summary = report.Summary };
        }

        var plan = await CompareAsync(settings, stateData, progress, cancellationToken).ConfigureAwait(false);
        if (trigger == NasSyncTrigger.Manual && confirmMassChange is not null)
            await AskAboutMassChangesAsync(plan, confirmMassChange).ConfigureAwait(false);

        // The last check before the first write – also after the questions, which may stay open for long: a drive letter
        // may lead elsewhere than when the settings were saved.
        if (plan.HasWork)
        {
            Checkpoint?.Invoke(OperationPoint.NasRootCheck, string.Empty);
            var errors = settings.ValidateNasRoots(groups.Select(group => group.Group), drives);
            if (errors.Count > 0)
            {
                report.NotStarted(errors);
                return new NasSyncResult { Outcome = NasSyncOutcome.NotStarted, Summary = report.Summary, LeftoverTemps = plan.Round.LeftoverTemps(Clock.GetUtcNow().UtcDateTime) };
            }
        }

        var writes = new WriteSettings(NoProgressTimeout, RenameAttempts, RenamePause, ReadTimeout, FreshReader, Checkpoint, log);
        var run = new SyncRun(plan, state, report, writes, saveState, Clock, progress, cancellationToken);
        try
        {
            foreach (var group in plan.Groups)
                await SyncGroupAsync(group, run).ConfigureAwait(false);
        }
        finally
        {
            run.Save();
        }

        var now = Clock.GetUtcNow().UtcDateTime;
        var unavailable = plan.Round.UnavailableRoots().Where(root => root.Place == RootPlace.Nas).ToList();
        if (unavailable.Count == 0)
        {
            state.LastSyncUtc = now;
            state.NotCopied = report.NotCopied;
            state.UnavailableSinceUtc = null;
        }
        else
        {
            state.UnavailableSinceUtc ??= now;
        }
        saveState();

        report.Finish(unavailable, groups.Where(group => group.HasValidPaths).Select(group => ReachabilityCache.RootOf(group.NasRoot)).OfType<string>(), ProbeTimeout);
        return new NasSyncResult
        {
            Outcome = unavailable.Count == 0 ? NasSyncOutcome.Finished : NasSyncOutcome.NasUnavailable,
            Summary = report.Summary,
            UnavailableRoots = unavailable,
            LeftoverTemps = plan.Round.LeftoverTemps(now),
        };
    }

    /// <summary>One question for each managed folder with a mass change (CLAUDE.md, rule 12), all of them before the first write.</summary>
    private static async Task AskAboutMassChangesAsync(NasPlan plan, Func<NasMassChange, Task<bool>> confirm)
    {
        foreach (var folder in plan.Groups.SelectMany(group => group.Folders))
        {
            if (folder.MassChange is { } change)
                folder.MassChangeConfirmed = await confirm(new NasMassChange(folder.Name, change, folder.Target)).ConfigureAwait(false);
        }
    }

    private async Task SyncGroupAsync(NasGroupPlan plan, SyncRun run)
    {
        // A NAS that stopped answering in an earlier group: one line about it at the end, nothing more is tried.
        var group = plan.Group;
        if (plan.NasUnavailable || (group.HasValidPaths && run.Round.StoppedAnswering(group.NasRoot, RootPlace.Nas)))
            return;

        foreach (var problem in plan.Problems)
            run.Report.NotCopiedAsAWhole(problem);
        if (plan.Files.Count == 0 && plan.Folders.Count == 0)
            return;

        var writer = new NasWriter(group, NewestBackupYear(plan), run.Writes.Log, run.Writes);
        try
        {
            await SyncFilesAsync(plan, writer, run).ConfigureAwait(false);
            foreach (var folder in plan.Folders)
                await SyncFolderAsync(folder, writer, run).ConfigureAwait(false);
        }
        catch (NoAnswerException)
        {
            // Not the NAS, so the folders on the PC: the rest of the group waits for the next synchronization.
            if (!run.Round.StoppedAnswering(group.NasRoot, RootPlace.Nas))
                run.Report.NotCopiedAsAWhole(PcUnavailable(group));
        }
    }

    // ------------------------------------------------------------------ Managed files (docs/rozbor_m4.md, 5)

    /// <summary>The copies in Working of all files first – the newest work is there –, then the ones in Current, then the missing backups.</summary>
    private async Task SyncFilesAsync(NasGroupPlan plan, NasWriter writer, SyncRun run)
    {
        var reports = plan.Files.ConvertAll(file => new NasFileReport(file));
        try
        {
            foreach (var kind in new[] { FolderKind.Working, FolderKind.Current })
            {
                foreach (var report in reports)
                {
                    foreach (var copy in report.Plan.Copies.Where(copy => copy.Kind == kind))
                        await SyncCopyAsync(copy, report, writer, run).ConfigureAwait(false);
                }
            }

            foreach (var report in reports)
            {
                foreach (var backup in report.Plan.Backups)
                    await SyncBackupAsync(backup, report, writer, run).ConfigureAwait(false);
            }
        }
        finally
        {
            // Whatever ended it, the log has everything that was written to the NAS.
            foreach (var report in reports)
                report.Write(run.Report, plan.Group.NasRoot);
        }
    }

    /// <summary>One copy in Working or Current (5.1 and 5.2); an adopted one changes only the state.</summary>
    private async Task SyncCopyAsync(NasCopyPlan copy, NasFileReport report, NasWriter writer, SyncRun run)
    {
        run.Token.ThrowIfCancellationRequested();
        var fileId = report.Plan.File.Id;
        if (copy.Decision == NasDecision.Adopt)
        {
            run.State.Record(fileId, copy.Kind, copy.Target, NasCopyFacts.Adopted(copy.Nas));
            run.Changed();
            return;
        }

        run.NextCopy();
        try
        {
            // 1. The missing folders on the NAS.
            Checkpoint?.Invoke(OperationPoint.NasFolder, copy.Target);
            await writer.EnsureFolderAsync(Path.GetDirectoryName(copy.Target)!, run.Token).ConfigureAwait(false);

            // 2. A copy that something else changed goes to Backup on the NAS first; without the backup it is not overwritten.
            var overwritten = copy.Decision == NasDecision.New ? null : new Expected(copy.Nas, Exact: false);
            if (copy.Decision == NasDecision.ChangedElsewhere)
            {
                overwritten = await KeepCopyAsync(copy, report, writer, run).ConfigureAwait(false);
                if (overwritten is null)
                    return;
            }

            // 3.–6. The copy over a temporary file.
            var (written, skipped) = await CopyAsync(copy.Source, copy.Target, overwritten, writer, run.Token).ConfigureAwait(false);
            if (written is null)
            {
                report.Skipped(copy.FolderName, skipped ?? string.Empty);
                return;
            }

            // 7. How the application left the copy, saved at once.
            report.Copied(copy.FolderName);
            Checkpoint?.Invoke(OperationPoint.NasState, copy.Target);
            run.State.Record(fileId, copy.Kind, copy.Target, written);
            run.Changed();
            run.Save();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or NoAnswerException))
        {
            await EnsureBothAnswerAsync(copy.Source, copy.Target, run.Round).ConfigureAwait(false);
            report.Failed(copy.FolderName, ReasonOf(ex));
        }
    }

    /// <summary>
    /// The safety net (5.3; CLAUDE.md, rule 5): the copy on the NAS that something else changed – or that the application has
    /// not synced yet – is saved to Backup on the NAS under the time of its last save. Null when it was not, then the copy
    /// must not be overwritten; otherwise what has to be on the NAS right before the overwrite.
    /// </summary>
    private async Task<Expected?> KeepCopyAsync(NasCopyPlan copy, NasFileReport report, NasWriter writer, SyncRun run)
    {
        var (onNas, reason) = await RecheckAsync(copy.Target, new Expected(copy.Nas, Exact: false), run.Token).ConfigureAwait(false);
        if (reason is not null)
        {
            report.Skipped(copy.FolderName, reason);
            return null;
        }

        var saved = onNas.LastWriteTimeUtc;
        try
        {
            Checkpoint?.Invoke(OperationPoint.NasKeepCopy, copy.Target);
            var backup = await writer.BackupAsync(copy.Target, BackupName.For(report.Plan.FileName, saved), saved.ToLocalTime().Year, saved, run.Token).ConfigureAwait(false);
            if (backup.AlreadyThere)
                report.Kept(LogLevel.Info, TextFormat.Format(Strings.Log_BackupAlreadyThere, report.Plan.Name, backup.Path));
            else
                report.Kept(LogLevel.Warning, TextFormat.Format(copy.HasState ? Strings.Log_NasCopyKept_Changed : Strings.Log_NasCopyKept_Unknown, report.Plan.Name, copy.FolderName, LocalTime(saved), backup.Path));
            return new Expected(onNas, Exact: true);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or NoAnswerException))
        {
            await EnsureAnswersAsync(copy.Target, RootPlace.Nas, run.Round).ConfigureAwait(false);
            report.Failed(copy.FolderName, TextFormat.Format(Strings.Reason_NasBackupFailed, writer.BackupFolder, ReasonOf(ex)));
            return null;
        }
    }

    /// <summary>A backup from the PC that the NAS does not have (5.4); it is only added.</summary>
    private async Task SyncBackupAsync(NasBackupPlan backup, NasFileReport report, NasWriter writer, SyncRun run)
    {
        run.Token.ThrowIfCancellationRequested();
        run.NextCopy();
        var part = Path.GetFileName(backup.Source);
        try
        {
            Checkpoint?.Invoke(OperationPoint.NasBackup, backup.Source);
            var facts = await FactsAsync(backup.Source, run.Token).ConfigureAwait(false);
            if (!facts.Exists)
            {
                report.Skipped(part, Strings.Reason_PcCopyMissing);
                return;
            }

            var copied = await writer.BackupAsync(backup.Source, backup.Name, backup.SavedLocal.Year, facts.LastWriteTimeUtc, run.Token).ConfigureAwait(false);
            if (!copied.AlreadyThere)
                report.BackupCopied();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or NoAnswerException))
        {
            await EnsureBothAnswerAsync(backup.Source, writer.BackupFolder, run.Round).ConfigureAwait(false);
            report.Failed(part, ReasonOf(ex));
        }
    }

    /// <summary>The newest year in the names of the backups the synchronization adds, for the one yearly move of the group.</summary>
    private int NewestBackupYear(NasGroupPlan plan) =>
        plan.Files.SelectMany(file => file.Backups.Select(backup => backup.SavedLocal.Year)
                .Concat(file.Copies.Where(copy => copy.Decision == NasDecision.ChangedElsewhere).Select(copy => copy.Nas.LastWriteTimeUtc.ToLocalTime().Year)))
            .DefaultIfEmpty(Clock.GetLocalNow().Year)
            .Max();

    // ------------------------------------------------------------------ One copy (docs/rozbor_m4.md, 5.2)

    /// <summary>
    /// Steps 3–6 of 5.2 for one file: the copy on the PC into a temporary file next to the target (the same before and after
    /// the read), its SHA-256 read back, the last look at the target and the rename. The target changes only by the rename,
    /// whole or not at all. Returns how the copy was left on the NAS, or why it was skipped; errors are thrown.
    /// </summary>
    /// <param name="source">The copy on the PC.</param>
    /// <param name="target">The copy on the NAS.</param>
    /// <param name="overwritten">What has to be on the NAS right before the overwrite; null for a new copy, which never replaces a file.</param>
    /// <param name="writer">The writer of the group.</param>
    /// <param name="cancellationToken">Ends the copy.</param>
    /// <param name="compared">Only this copy on the PC is copied; null = the one that is there now.</param>
    private async Task<(NasCopyFacts? Written, string? Skipped)> CopyAsync(string source, string target, Expected? overwritten, NasWriter writer, CancellationToken cancellationToken, FileFacts? compared = null)
    {
        // 3. The copy on the PC; a document open there is copied as it was last saved.
        Checkpoint?.Invoke(OperationPoint.NasReadPc, source);
        var before = await FactsAsync(source, cancellationToken).ConfigureAwait(false);
        if (!before.Exists)
            return (null, Strings.Reason_PcCopyMissing);
        if (compared is { } seen && !NasComparer.Same(seen, before))
            return (null, Strings.Reason_PcCopyChangedWhileReading);

        WrittenTemp? temporary = null;
        try
        {
            temporary = await writer.WriteTempAsync(source, target, before.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
            Checkpoint?.Invoke(OperationPoint.NasPcRead, source);
            var after = await FactsAsync(source, cancellationToken).ConfigureAwait(false);
            if (!after.Exists || after.Length != before.Length || after.LastWriteTimeUtc != before.LastWriteTimeUtc || temporary.Length != before.Length)
                return (null, Strings.Reason_PcCopyChangedWhileReading);

            // 4. The temporary file read back. Its facts as the NAS keeps them go to the state: were the copy saved by
            //    someone else right after the rename, the state does not take it for ours.
            Checkpoint?.Invoke(OperationPoint.NasVerify, temporary.Path);
            await writer.VerifyAsync(temporary, cancellationToken).ConfigureAwait(false);
            var left = await FactsAsync(temporary.Path, cancellationToken).ConfigureAwait(false);

            // 5. Right before the overwrite: nobody has the copy on the NAS open and it is still the compared one.
            Checkpoint?.Invoke(OperationPoint.NasFinalCheck, target);
            if (overwritten is not null && (await RecheckAsync(target, overwritten, cancellationToken).ConfigureAwait(false)).Reason is { } reason)
                return (null, reason);

            // 6. The rename: a new copy without an overwrite, so a file that appeared meanwhile is never replaced.
            Checkpoint?.Invoke(OperationPoint.NasRename, target);
            try
            {
                await writer.CommitAsync(temporary, target, overwrite: overwritten is not null, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex) when (overwritten is null && ServerSyncService.AlreadyExists(ex))
            {
                return (null, Strings.Reason_AppearedOnPc_OnNas);
            }
            catch (Exception ex) when (overwritten is not null && RootedWriter.IsInUse(ex))
            {
                return (null, Strings.Reason_TargetInUse);
            }

            var hash = temporary.Hash;
            temporary = null;
            return (new NasCopyFacts { LastWriteUtc = left.LastWriteTimeUtc, Length = left.Length, Hash = hash }, null);
        }
        finally
        {
            writer.Discard(temporary);
        }
    }

    /// <summary>
    /// The copy on the NAS right before it is saved or overwritten: not open – the lock by its name, its content is never
    /// read – and still what the comparison saw, through an open handle. Returns its facts and why it must stay, or null.
    /// </summary>
    private async Task<(FileFacts OnNas, string? Reason)> RecheckAsync(string target, Expected expected, CancellationToken cancellationToken)
    {
        if (await FileOps.WithTimeoutAsync(() => FreshReader.FindLock(target), ReadTimeout, cancellationToken).ConfigureAwait(false) is { } found)
            return (default, TextFormat.Format(Strings.Reason_NasCopyLocked, Path.GetFileName(found.LockFilePath)));

        var now = await FactsAsync(target, cancellationToken).ConfigureAwait(false);
        if (!now.Exists)
            return (now, Strings.Reason_PcCopyMissing_OnNas);

        var same = NasComparer.Same(expected.Facts, now) && (!expected.Exact || now.LastWriteTimeUtc == expected.Facts.LastWriteTimeUtc);
        return (now, same ? null : Strings.Reason_PcCopyChanged_OnNas);
    }

    private Task<FileFacts> FactsAsync(string path, CancellationToken cancellationToken) =>
        FileOps.WithTimeoutAsync(() => FreshReader.ReadFacts(path), ReadTimeout, cancellationToken);

    /// <summary>After an error of a copy: whether the NAS and the PC still answer (<see cref="EnsureAnswersAsync"/>).</summary>
    private async Task EnsureBothAnswerAsync(string onPc, string onNas, ReadRound round)
    {
        await EnsureAnswersAsync(onNas, RootPlace.Nas, round).ConfigureAwait(false);
        await EnsureAnswersAsync(onPc, RootPlace.WorkingFolders, round).ConfigureAwait(false);
    }

    /// <summary>
    /// The copy on the NAS that may be overwritten. From the listing of the comparison the time is taken within 2 s; after
    /// the copy was saved to Backup exactly – the saved and the overwritten version must be one.
    /// </summary>
    private sealed record Expected(FileFacts Facts, bool Exact);

    /// <summary>What one running synchronization works with: the round of reads, the state and its saves, the log, the settings of its writes and the progress.</summary>
    private sealed class SyncRun(NasPlan plan, NasSyncState state, NasReport report, WriteSettings writes, Action saveState, TimeProvider clock, IProgress<NasSyncProgress>? progress, CancellationToken cancellationToken)
    {
        private readonly int _copies = plan.Groups.Sum(group => group.Files.Sum(file => file.Backups.Count + file.Copies.Count(copy => copy.Decision != NasDecision.Adopt)));
        private DateTimeOffset _saved = clock.GetUtcNow();
        private bool _changed;
        private int _copy;

        public ReadRound Round => plan.Round;

        public NasSyncState State => state;

        public NasReport Report => report;

        public WriteSettings Writes => writes;

        public CancellationToken Token => cancellationToken;

        /// <summary>The next copy or backup of a managed file, for the bottom bar.</summary>
        public void NextCopy() => progress?.Report(new NasSyncProgress(NasSyncPhase.Copying, ++_copy, _copies));

        /// <summary>The next file of a managed folder, for the bottom bar.</summary>
        public void NextFile(string folder, int number, int count) => progress?.Report(new NasSyncProgress(NasSyncPhase.Copying, number, count, folder));

        /// <summary>The state changed; the next <see cref="Save"/> writes it.</summary>
        public void Changed() => _changed = true;

        /// <summary>Saves the state when it changed.</summary>
        public void Save()
        {
            if (!_changed)
                return;

            _changed = false;
            saveState();
            _saved = clock.GetUtcNow();
        }

        /// <summary>Saves a changed state at most every 2 s: a managed folder may have hundreds of small files.</summary>
        public void SaveInBatches()
        {
            if (clock.GetUtcNow() - _saved >= ServerSyncService.FolderSaveInterval)
                Save();
        }
    }
}
