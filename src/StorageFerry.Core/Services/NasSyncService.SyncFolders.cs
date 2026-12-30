// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The managed folders in the synchronization (docs/rozbor_m4.md, 6): new and changed files from the PC, without backups.
/// A copy on the NAS that something else changed never gets here – the comparison left it out with a line for the log, so
/// it is not overwritten (CLAUDE.md, rule 5) –, and nothing is deleted on the NAS. A folder with a mass change that nobody
/// confirmed is left out as a whole (rule 12).
/// </summary>
public sealed partial class NasSyncService
{
    private async Task SyncFolderAsync(NasFolderPlan plan, NasWriter writer, SyncRun run)
    {
        // The new files too: ransomware writes its own ones next to the files it has overwritten.
        if (plan is { MassChange: { } change, MassChangeConfirmed: false })
        {
            run.Report.NotCopiedAsAWhole(new NasProblem(LogLevel.Warning, TextFormat.Format(Strings.Log_NasMassChange, plan.Name, change.Changed, change.Known)));
            return;
        }

        if (plan.MissingOnPc)
            run.Report.MissingOnPc(plan.Name);

        var report = new NasFolderReport(plan);
        var count = plan.Files.Count(file => file.Decision != NasDecision.Adopt);
        var number = 0;
        try
        {
            foreach (var file in plan.Files)
            {
                run.Token.ThrowIfCancellationRequested();
                if (file.Decision == NasDecision.Adopt)
                {
                    Record(plan, file, NasCopyFacts.Adopted(file.Nas), run);
                    continue;
                }

                run.NextFile(plan.Name, ++number, count);
                await SyncFolderFileAsync(plan, file, report, writer, run).ConfigureAwait(false);
            }

            if (plan.Gone.Count > 0 && run.State.FindFolder(plan.Folder.Id, plan.Target) is { } records)
            {
                foreach (var path in plan.Gone)
                    records.Files.Remove(path);
                run.Changed();
            }
        }
        finally
        {
            // Whatever ended it, the log has everything that was written to the NAS.
            report.Write(run.Report);
        }
    }

    /// <summary>One file of a managed folder: the steps of 5.2 without the second one – there are no backups.</summary>
    private async Task SyncFolderFileAsync(NasFolderPlan plan, NasFolderFilePlan file, NasFolderReport report, NasWriter writer, SyncRun run)
    {
        var source = Path.Combine(plan.Source, file.RelativePath);
        var target = Path.Combine(plan.Target, file.RelativePath);
        var isNew = file.Decision == NasDecision.New;
        try
        {
            // 1. The missing folders on the NAS, only because of this file.
            Checkpoint?.Invoke(OperationPoint.NasFolder, target);
            await writer.CreateFoldersAsync(Path.GetDirectoryName(target)!, report.Created, run.Token).ConfigureAwait(false);

            // 3.–6. The copy over a temporary file; a new one never replaces a file, a changed one only the compared copy. A
            // file the mass change did not count must still be the counted one, or it would slip past the guard.
            var (written, skipped) = await CopyAsync(source, target, isNew ? null : new Expected(file.Nas, Exact: false), writer, run.Token, file.MatchesBaseline ? file.Pc : null).ConfigureAwait(false);
            if (written is null)
            {
                report.Skipped(file.RelativePath, skipped ?? string.Empty);
                return;
            }

            // 7. How the application left the copy.
            report.Copied(isNew);
            run.Report.FileOnly(LogLevel.Success, TextFormat.Format(Strings.Log_NasFolderFileCopied, plan.Name, file.RelativePath, target, isNew ? Strings.Log_FolderFile_New : Strings.Log_FolderFile_Overwritten));
            Checkpoint?.Invoke(OperationPoint.NasState, target);
            Record(plan, file, written, run);
            run.SaveInBatches();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or NoAnswerException))
        {
            run.Save();
            await EnsureBothAnswerAsync(source, target, run.Round).ConfigureAwait(false);
            report.Failed(file.RelativePath, ReasonOf(ex));
        }
    }

    private static void Record(NasFolderPlan plan, NasFolderFilePlan file, NasCopyFacts facts, SyncRun run)
    {
        run.State.GetFolder(plan.Folder.Id, plan.Target).Files[file.RelativePath] = facts;
        run.Changed();
    }
}
