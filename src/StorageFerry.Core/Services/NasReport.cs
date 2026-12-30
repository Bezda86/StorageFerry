// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>What starts a synchronization to the NAS (docs/rozbor_m4.md, 3); what the log in the window shows depends on it (10).</summary>
public enum NasSyncTrigger
{
    /// <summary>The button Sync now: the log says everything, also that there was nothing to copy.</summary>
    Manual,

    /// <summary>After a download or an upload: what was copied and every problem.</summary>
    AfterOperation,

    /// <summary>Some minutes after the last save: what was copied; a problem shows in the window once while the application runs.</summary>
    Automatic,
}

/// <summary>
/// What the log in the window has already shown about the synchronization while the application runs
/// (docs/rozbor_m4.md, 10): the automatic one does not repeat the same problem after every save.
/// </summary>
internal sealed class NasLogMemory
{
    private readonly HashSet<string> _texts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unavailable = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Remembers the text; true when it was not shown yet.</summary>
    public bool Remember(string text) => _texts.Add(text);

    /// <summary>Remembers that the NAS does not answer; true when it was not reported since it answered last.</summary>
    public bool RememberUnavailable(string root) => _unavailable.Add(root);

    /// <summary>The NAS answers again: the next time it does not, it is reported anew.</summary>
    public void Forget(string root) => _unavailable.Remove(root);
}

/// <summary>
/// The log of one synchronization to the NAS and its numbers (docs/rozbor_m4.md, 10): what was copied is always shown,
/// everything else the automatic synchronization shows only once while the application runs – log.txt has it every time.
/// </summary>
internal sealed class NasReport(AppLog log, NasSyncTrigger trigger, NasLogMemory memory)
{
    private readonly List<string> _missingOnPc = [];
    private bool _stayDifferent;

    /// <summary>The files copied, skipped and failed; each file is skipped or failed at most once.</summary>
    public OperationSummary Summary { get; } = new();

    /// <summary>How many files (and folders or groups skipped as a whole) were not copied.</summary>
    public int NotCopied => Summary.Skipped + Summary.Failed;

    /// <summary>Something that was copied; always in the window.</summary>
    public void Copied(string text) => log.Success(text);

    /// <summary>Folders created on the NAS; always in the window.</summary>
    public void Created(string text) => log.Info(text);

    /// <summary>A line only for log.txt (each copied file of a managed folder).</summary>
    public void FileOnly(LogLevel level, string text) => log.FileOnly(level, text);

    /// <summary>A line of the window; the automatic synchronization does not repeat it there. Returns whether the window shows it.</summary>
    public bool Line(LogLevel level, string text)
    {
        var shown = memory.Remember(text) || trigger != NasSyncTrigger.Automatic;
        if (shown)
            log.Add(level, text);
        else
            log.FileOnly(level, text);
        return shown;
    }

    /// <summary>
    /// The files of one managed folder that were not copied: at most <see cref="ServerSyncService.MaxFolderProblems"/> in
    /// the window and one line about the rest, all of them in log.txt.
    /// </summary>
    public void Problems(string folderName, IEnumerable<NasProblem> problems)
    {
        var shown = 0;
        var more = 0;
        foreach (var problem in problems)
        {
            var show = memory.Remember(problem.Text) || trigger != NasSyncTrigger.Automatic;
            if (show && shown < ServerSyncService.MaxFolderProblems)
            {
                log.Add(problem.Level, problem.Text);
                shown++;
                continue;
            }

            log.FileOnly(problem.Level, problem.Text);
            if (show)
                more++;
        }

        if (more > 0)
            log.Warning(TextFormat.Format(Strings.Log_FolderMore, folderName, more));
    }

    /// <summary>A group, or a folder of it, that was skipped as a whole; it counts as one.</summary>
    public void NotCopiedAsAWhole(NasProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        Line(problem.Level, problem.Text);
        Count(copied: false, problem.Level);
    }

    /// <summary>One file in the numbers: something of it was copied, and the worst of what was not (null = nothing).</summary>
    public void Count(bool copied, LogLevel? problem)
    {
        if (copied)
            Summary.Done++;
        if (problem == LogLevel.Error)
            Summary.Failed++;
        else if (problem is not null)
            Summary.Skipped++;
    }

    /// <summary>A file or a managed folder that is only on the NAS, where it stays; only the manual synchronization names them.</summary>
    public void MissingOnPc(string name) => _missingOnPc.Add(name);

    /// <summary>
    /// Files of a managed folder that stay on one side: only on the NAS and not copied there by the application (6.4), or
    /// on the PC and never transferred (CLAUDE.md, rule 11). The manual synchronization always says it, the others once
    /// while the application runs; they do not count as not copied.
    /// </summary>
    public void StayDifferent(string text)
    {
        _stayDifferent = true;
        if (memory.Remember(text) || trigger == NasSyncTrigger.Manual)
            log.Warning(text);
        else
            log.FileOnly(LogLevel.Warning, text);
    }

    /// <summary>The check of the root folders before the first write failed: nothing was written to any NAS.</summary>
    public void NotStarted(IEnumerable<string> errors)
    {
        foreach (var error in errors)
            Line(LogLevel.Error, TextFormat.Format(Strings.Log_OperationNotStarted, error));
        Summary.NotStarted = true;
    }

    /// <summary>
    /// The end of the log: the NAS that did not answer – one line per root, from the automatic synchronization once until it
    /// answers again –, what is missing on the PC, and the summary. The automatic synchronization shows the summary only
    /// when it copied something.
    /// </summary>
    /// <param name="unavailable">The roots of the NAS that did not answer.</param>
    /// <param name="roots">All roots of the NAS of this synchronization.</param>
    /// <param name="probeTimeout">How long a root may take to answer.</param>
    public void Finish(IReadOnlyList<UnavailableRoot> unavailable, IEnumerable<string> roots, TimeSpan probeTimeout)
    {
        ArgumentNullException.ThrowIfNull(unavailable);
        foreach (var root in unavailable)
            Unavailable(root, probeTimeout);
        foreach (var root in roots.Where(root => !unavailable.Any(found => string.Equals(found.Root, root, StringComparison.OrdinalIgnoreCase))))
            memory.Forget(root);

        if (trigger == NasSyncTrigger.Manual && _missingOnPc.Count > 0)
            log.Info(TextFormat.Format(Strings.Log_NasMissingOnPc, FolderReport.Names(_missingOnPc)));

        var summary = TextFormat.Format(trigger == NasSyncTrigger.Automatic ? Strings.Log_NasAutoSyncDone : Strings.Log_NasSyncDone, Summary.Text);
        if (Summary.Done + NotCopied == 0)
        {
            // Nothing to copy: only the button gets an answer. With files that stay on one side not everything is the same.
            if (trigger == NasSyncTrigger.Manual && unavailable.Count == 0)
                log.Success(_missingOnPc.Count > 0 || _stayDifferent ? summary : Strings.Log_NasUpToDate);
        }
        else if (trigger == NasSyncTrigger.Automatic && Summary.Done == 0)
        {
            log.FileOnly(Summary.Level, summary);
        }
        else
        {
            log.Add(Summary.Level, summary);
        }
    }

    private void Unavailable(UnavailableRoot root, TimeSpan probeTimeout)
    {
        var text = root.StoppedAnswering
            ? TextFormat.Format(Strings.Log_NasStoppedAnswering, root.Root)
            : TextFormat.Format(Strings.Log_NasUnavailable, root.Root, ServerSyncService.Seconds(probeTimeout));
        if (memory.RememberUnavailable(root.Root) || trigger != NasSyncTrigger.Automatic)
            log.Warning(text);
        else
            log.FileOnly(LogLevel.Warning, text);
    }
}

/// <summary>
/// The lines of one managed file (docs/rozbor_m4.md, 10): the copies on the NAS that were saved to Backup first, one line
/// with everything that was copied, and what was not copied. The copies in Working of all files come before the ones in
/// Current, so the lines wait here until the group is done.
/// </summary>
internal sealed class NasFileReport(NasFilePlan plan)
{
    private readonly List<(LogLevel Level, string Text)> _kept = [];
    private readonly List<string> _folders = [];
    private readonly List<NasProblem> _problems = [.. plan.Problems];
    private int _backups;

    public NasFilePlan Plan { get; } = plan;

    /// <summary>The copy in the folder on the NAS was copied.</summary>
    public void Copied(string folderName) => _folders.Add(folderName);

    /// <summary>A backup that was missing on the NAS was copied.</summary>
    public void BackupCopied() => _backups++;

    /// <summary>A different copy on the NAS was saved to Backup there (5.3).</summary>
    public void Kept(LogLevel level, string text) => _kept.Add((level, text));

    /// <summary>The copy was not made; it follows with the next synchronization.</summary>
    public void Skipped(string part, string reason) => _problems.Add(new NasProblem(LogLevel.Warning, TextOf(part, reason)));

    /// <summary>The copy failed.</summary>
    public void Failed(string part, string reason) => _problems.Add(new NasProblem(LogLevel.Error, TextOf(part, reason)));

    public void Write(NasReport report, string nasRoot)
    {
        ArgumentNullException.ThrowIfNull(report);
        foreach (var (level, text) in _kept)
            report.Line(level, text);

        var parts = new List<string>(_folders);
        if (_backups > 0)
            parts.Add(TextFormat.Format(Strings.Log_NasPart_Backups, _backups));
        if (parts.Count > 0)
            report.Copied(TextFormat.Format(Strings.Log_NasCopied, Plan.Name, string.Join(", ", parts), nasRoot));

        foreach (var problem in _problems)
            report.Line(problem.Level, problem.Text);
        report.Count(parts.Count > 0, _problems.Count == 0 ? null : _problems.Max(problem => problem.Level));

        if (Plan.MissingOnPc.Count > 0)
            report.MissingOnPc($"{Plan.Name} ({string.Join(", ", Plan.MissingOnPc)})");
    }

    private string TextOf(string part, string reason) => TextFormat.Format(Strings.Log_NasNotCopied, Plan.Name, part, reason);
}

/// <summary>
/// The lines of one managed folder (docs/rozbor_m4.md, 10): the created folders, one line with the number of the new and
/// changed files, the files that were not copied, the ones that are never transferred and the ones that are only on the NAS.
/// </summary>
internal sealed class NasFolderReport(NasFolderPlan plan)
{
    private readonly List<string> _createdFolders = [];
    private readonly List<string> _createdSubfolders = [];
    private readonly List<NasProblem> _problems = [.. plan.Problems];
    private int _new;
    private int _changed;

    /// <summary>A folder created on the NAS: the managed folder and the folders above it by their full path, the subfolders in one line.</summary>
    public void Created(string folder)
    {
        if (PathRules.Normalize(folder).StartsWith(PathRules.Normalize(plan.Target) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            _createdSubfolders.Add(Path.GetRelativePath(plan.Target, folder));
        else
            _createdFolders.Add(folder);
    }

    /// <summary>A file was copied: a new one, or one over its older copy.</summary>
    public void Copied(bool isNew)
    {
        if (isNew)
            _new++;
        else
            _changed++;
    }

    /// <summary>The file was not copied; it follows with the next synchronization.</summary>
    public void Skipped(string relativePath, string reason) => _problems.Add(new NasProblem(LogLevel.Warning, TextOf(relativePath, reason)));

    /// <summary>The copy of the file failed.</summary>
    public void Failed(string relativePath, string reason) => _problems.Add(new NasProblem(LogLevel.Error, TextOf(relativePath, reason)));

    public void Write(NasReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        foreach (var folder in _createdFolders)
            report.Created(TextFormat.Format(Strings.Log_FolderCreated, folder));
        if (_createdSubfolders.Count > 0)
            report.Created(TextFormat.Format(Strings.Log_FolderCreatedOnPc_OnNas, plan.Name, FolderReport.Names(_createdSubfolders)));

        var parts = new List<string>();
        if (_new > 0)
            parts.Add(TextFormat.Format(Strings.Log_Part_New, _new));
        if (_changed > 0)
            parts.Add(TextFormat.Format(Strings.Log_Part_Changed, _changed));
        if (parts.Count > 0)
            report.Copied(TextFormat.Format(Strings.Log_NasCopied, plan.Name, string.Join(", ", parts), plan.Target));

        report.Problems(plan.Name, _problems);
        if (plan.NotTransferred.Count > 0)
            report.StayDifferent(TextFormat.Format(Strings.Log_FolderNotTransferred, plan.Name, plan.NotTransferred.Count, FolderReport.Names(plan.NotTransferred)));
        if (plan.OnlyOnNas.Count > 0)
            report.StayDifferent(TextFormat.Format(Strings.Log_NasOnlyOnNas, plan.Name, plan.OnlyOnNas.Count, FolderReport.Names(plan.OnlyOnNas)));

        for (var copied = 0; copied < _new + _changed; copied++)
            report.Count(copied: true, problem: null);
        foreach (var problem in _problems)
            report.Count(copied: false, problem.Level);
    }

    private string TextOf(string relativePath, string reason) => TextFormat.Format(Strings.Log_NasNotCopied, plan.Name, relativePath, reason);
}
