// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>What became of one file of the download or the upload.</summary>
internal enum FileOutcome
{
    Done,
    Skipped,
    Failed,
}

/// <summary>
/// Helpers shared by the download and the upload: reads with the time limit, the comparison of facts, the reasons for the
/// log. Nothing here writes – the writes are in <see cref="WorkingWriter"/> and <see cref="ServerWriter"/>.
/// </summary>
public sealed partial class ServerSyncService
{
    /// <summary>For all writers of one operation: made once at its start.</summary>
    private WriteSettings NewWrites(AppLog log) => new(NoProgressTimeout, RenameAttempts, RenamePause, ReadTimeout, FreshReader, Checkpoint, log);

    /// <summary>A read right before a write, with the limit of one read (CLAUDE.md, rule 6).</summary>
    private Task<T> FreshAsync<T>(Func<T> read, CancellationToken cancellationToken) =>
        FileOps.WithTimeoutAsync(read, ReadTimeout, cancellationToken);

    private Task<FileFacts> FactsAsync(string path, CancellationToken cancellationToken) =>
        FreshAsync(() => FreshReader.ReadFacts(path), cancellationToken);

    /// <summary>
    /// The lock of the document right before a write, found by the names of its lock files opened only for their
    /// attributes (docs/rozbor_m3.md, 22.4). Its content is never read here: who has the document open comes from what
    /// the check read when the lock has the same size and time, otherwise the user is unknown.
    /// </summary>
    private async Task<LockInfo?> LockAsync(string filePath, CancellationToken cancellationToken)
    {
        var found = await FreshAsync(() => FreshReader.FindLock(filePath), cancellationToken).ConfigureAwait(false);
        if (found is null)
            return null;
        if (found.Facts is not { } facts)
            return LockDetector.Parse(found.Application, found.LockFilePath, null, Clock.GetLocalNow().DateTime);

        var content = _lockContents.TryGet(found.LockFilePath, facts.Length, facts.LastWriteTimeUtc, out var remembered) ? remembered : null;
        return LockDetector.Parse(found.Application, found.LockFilePath, content, facts.LastWriteTimeUtc.ToLocalTime());
    }

    /// <summary>SHA-256 read with shared access; null when it could not be read in time.</summary>
    private async Task<string?> TryHashAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await FileOps.WithTimeoutAsync(() => Reader.ComputeHash(path), ReadTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The same file as before: existence, size and the exact time of the last change.</summary>
    private static bool SameFacts(FileFacts a, FileFacts b) =>
        a.Exists == b.Exists && (!a.Exists || (a.Length == b.Length && a.LastWriteTimeUtc == b.LastWriteTimeUtc));

    /// <summary>The file on the server is still the version of the baseline: size and time within 2 s (as the check, M2).</summary>
    private static bool MatchesBaseline(FileFacts server, long? length, DateTime? lastWriteUtc) =>
        server.Exists && length == server.Length && lastWriteUtc is { } recorded && FileOps.TimesEqual(recorded, server.LastWriteTimeUtc);

    /// <summary>
    /// The copy in Current differs from what it should be: with a baseline its size and time first, then its SHA-256
    /// against the baseline; without one, its SHA-256 against the version from the server.
    /// </summary>
    private async Task<bool> CurrentDiffersAsync(string currentFile, FileFacts current, long? baseLength, DateTime? baseTime, string? baseHash, string serverHash, CancellationToken cancellationToken)
    {
        if (!current.Exists)
            return false;
        if (baseHash is not null && baseLength == current.Length && baseTime is { } recorded && FileOps.TimesEqual(recorded, current.LastWriteTimeUtc))
            return false;

        var hash = await FileOps.WithTimeoutAsync(() => Reader.ComputeHash(currentFile), ReadTimeout, cancellationToken).ConfigureAwait(false);
        return !string.Equals(hash, baseHash ?? serverHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The sentences about the folders of these kinds in whose place is a link, or null: the operation would write there (CLAUDE.md, rule 10).</summary>
    private static string? LinkReason(FileCheckResult check, params FolderKind[] written)
    {
        var sentences = check.LinkedFolders.Where(link => written.Contains(link.Kind)).Select(link => IsLinkSentence(link.Path)).ToList();
        return sentences.Count == 0 ? null : Join(sentences);
    }

    /// <summary>
    /// Why the status itself rules the operation out: its sentences say it all, so a link in place of a folder of the group
    /// is not added. Without them the status is Error because Working is a link that leads nowhere, and the links are the
    /// reason (docs/rozbor_m4b.md, 3.1).
    /// </summary>
    private static string StatusReason(FileCheckResult check, params FolderKind[] folders) =>
        check.Detail.Length > 0 ? check.Detail : LinkReason(check, folders)!;

    /// <summary>
    /// The sentence about the year in Archive that is a link and where one of the backups of the file belongs, or null
    /// (docs/rozbor_m4b.md, 3.2). The folders of a group are read once per preparation (<paramref name="groups"/>).
    /// </summary>
    /// <param name="savedUtc">The last saves of the copies that go to Backup, in the order of the operation.</param>
    private async Task<string?> LinkedYearReasonAsync(CheckItem item, Dictionary<FolderGroup, LinkedYears?> groups, IReadOnlyList<DateTime> savedUtc, CancellationToken cancellationToken)
    {
        if (!groups.TryGetValue(item.Group, out var years))
        {
            years = await ReadLinkedYearsAsync(item, cancellationToken).ConfigureAwait(false);
            groups.Add(item.Group, years);
        }

        return years?.InTheWayOf(savedUtc) is { } folder ? IsLinkSentence(folder) : null;
    }

    /// <summary>The years in Archive that are links; null when there are none or it cannot be found out – then the writer decides right before the write.</summary>
    private async Task<LinkedYears?> ReadLinkedYearsAsync(CheckItem item, CancellationToken cancellationToken)
    {
        try
        {
            var archive = await FreshAsync(() => ListOrEmpty(item.ArchiveFolder!), cancellationToken).ConfigureAwait(false);
            return archive.Subfolders.Any(LinkedYears.IsYearLink)
                ? new LinkedYears(archive, await FreshAsync(() => ListOrEmpty(item.BackupFolder!), cancellationToken).ConfigureAwait(false))
                : null;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The listing of the folder; empty when it does not exist yet.</summary>
    private FolderListing ListOrEmpty(string folder)
    {
        try
        {
            return Reader.ListDirectory(folder);
        }
        catch (DirectoryNotFoundException)
        {
            return new FolderListing(folder, []);
        }
    }

    /// <summary>The working folders do not answer: the sentence of the check for the place (NAS or drive).</summary>
    private string WorkingFoldersUnavailable(CheckItem item) =>
        TextFormat.Format(item.WorkingFoldersOnNas ? Strings.Check_WorkingFoldersUnavailable_Nas : Strings.Check_WorkingFoldersUnavailable_Disk, item.WorkingRoot, Seconds(ProbeTimeout));

    private string WorkingFoldersUnavailable(FolderCheckItem item) =>
        TextFormat.Format(item.WorkingFoldersOnNas ? Strings.Check_WorkingFoldersUnavailable_Nas : Strings.Check_WorkingFoldersUnavailable_Disk, item.WorkingRoot, Seconds(ProbeTimeout));

    private string ServerUnavailable() => TextFormat.Format(Strings.Check_ServerUnavailable, Seconds(ProbeTimeout));

    /// <summary>The lock with the advice when it was probably left behind by a crash (M2).</summary>
    private string WithAdvice(string sentence, LockInfo lockInfo) =>
        lockInfo.StaleAdvice(Processes, Clock.GetLocalNow().DateTime) is { } advice ? sentence + " " + advice : sentence;

    /// <summary>A readable reason of an error of a write for the log.</summary>
    private string ReasonOf(Exception error) => error switch
    {
        NoProgressException noProgress => TextFormat.Format(Strings.Reason_NoProgress, Seconds(noProgress.Limit)),
        TimeoutException => TextFormat.Format(Strings.Reason_NoProgress, Seconds(ReadTimeout)),
        HashMismatchException => Strings.Reason_HashMismatch,
        _ when WorkingWriter.IsInUse(error) => Strings.Reason_TargetInUse,
        _ => error.Message,
    };

    private static FileOutcome Skip(AppLog log, string format, string name, string reason)
    {
        log.Warning(TextFormat.Format(format, name, reason));
        return FileOutcome.Skipped;
    }

    /// <summary>The check before the first write of the operation (docs/rozbor_m3.md, 10.1); false = nothing may be written.</summary>
    private static bool WorkingFoldersAllowed(AppSettings settings, IEnumerable<CheckItem> items, IDriveLookup drives, AppLog log) =>
        WorkingFoldersAllowed(settings, items.Select(item => item.Group), drives, log);

    /// <summary>The same for the groups of the files and of the managed folders of the operation (docs/rozbor_m3b.md, 6.3 and 7.3).</summary>
    private static bool WorkingFoldersAllowed(AppSettings settings, IEnumerable<FolderGroup> groups, IDriveLookup drives, AppLog log)
    {
        var errors = WorkingFoldersGuard.Check(settings, groups, drives);
        foreach (var error in errors)
            log.Error(TextFormat.Format(Strings.Log_OperationNotStarted, error));
        return errors.Count == 0;
    }

    private static void Count(OperationSummary summary, FileOutcome outcome)
    {
        switch (outcome)
        {
            case FileOutcome.Done:
                summary.Done++;
                break;
            case FileOutcome.Skipped:
                summary.Skipped++;
                break;
            default:
                summary.Failed++;
                break;
        }
    }
}
