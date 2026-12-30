// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The check (docs/rozbor_m2.md, 2–9): after the start only the working folders, with Check server (F5) the server too.
/// Each round checks the roots of all paths at once, then file by file the folders, the listings, the facts, the locks,
/// the Subject and – only when the time or the size differs from the baseline – the SHA-256 of the copies. The content of
/// a lock and the Subject are read only when the lock or the document is new or changed (docs/rozbor_m3.md, 22.4). Every
/// read on the disk or the network goes through <see cref="ICheckReader"/> with a time limit; nothing is written anywhere.
/// </summary>
public sealed partial class ServerSyncService
{
    /// <summary>Check after the start and after saving the settings: only the working folders, the server is not touched.</summary>
    public Task<CheckRoundResult> CheckLocalAsync(IReadOnlyList<CheckItem> items, SyncStateData state, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        RunAsync(items, [], state, withServer: false, progress, cancellationToken);

    /// <summary>
    /// The same with the managed folders (docs/rozbor_m3b.md, 4.6): their trees on the PC against the baselines. The
    /// progress counts the files and then the folders, each folder as one item.
    /// </summary>
    public Task<CheckRoundResult> CheckLocalAsync(IReadOnlyList<CheckItem> items, IReadOnlyList<FolderCheckItem> folders, SyncStateData state, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        RunAsync(items, folders, state, withServer: false, progress, cancellationToken);

    /// <summary>Check server (F5): the working folders and the server.</summary>
    public Task<CheckRoundResult> CheckAsync(IReadOnlyList<CheckItem> items, SyncStateData state, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        RunAsync(items, [], state, withServer: true, progress, cancellationToken);

    /// <summary>
    /// The same with the managed folders (docs/rozbor_m3b.md, 4 and 5): their trees on the PC and on the server compared
    /// file by file. The progress counts the files and then the folders, each folder as one item (10).
    /// </summary>
    public Task<CheckRoundResult> CheckAsync(IReadOnlyList<CheckItem> items, IReadOnlyList<FolderCheckItem> folders, SyncStateData state, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        RunAsync(items, folders, state, withServer: true, progress, cancellationToken);

    /// <summary>
    /// For Open both folders: whether the folder exists, is missing or does not answer, and whether the file in it
    /// exists – both with the time limits (CLAUDE.md, rule 6). Nothing is created.
    /// </summary>
    public async Task<(DirectoryState Folder, bool FileExists)> ProbeForOpeningAsync(string folder, string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);

        var state = await NewRound(ProbeTimeout).ProbeAsync(folder).ConfigureAwait(false);
        if (state != DirectoryState.Exists)
            return (state, false);

        try
        {
            var facts = await FileOps.WithTimeoutAsync(() => Reader.ReadFacts(file), ReadTimeout).ConfigureAwait(false);
            return (state, facts.Exists);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return (state, false);
        }
    }

    /// <summary>
    /// For Open both folders of a managed folder (docs/rozbor_m3b.md, 5.2): whether the folder exists, is missing or does
    /// not answer, with the time limit (CLAUDE.md, rule 6). Nothing is created.
    /// </summary>
    public Task<DirectoryState> ProbeFolderForOpeningAsync(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        return NewRound(ProbeTimeout).ProbeAsync(folder);
    }

    private async Task<CheckRoundResult> RunAsync(IReadOnlyList<CheckItem> items, IReadOnlyList<FolderCheckItem> folders, SyncStateData state, bool withServer, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(state);

        var round = new ReadRound(NewRound(ProbeTimeout), Reader, ReadTimeout);

        // The roots of all paths at once: without the VPN and the NAS the round waits once for the limit, not once per group.
        var roots = items.Where(item => item.HasValidPaths)
            .SelectMany(item => withServer
                ? new[] { (Path: item.WorkingFolder!, Place: RootPlace.WorkingFolders), (Path: item.ServerFolder!, Place: RootPlace.Server) }
                : [(Path: item.WorkingFolder!, Place: RootPlace.WorkingFolders)])
            .Concat(folders.Where(folder => folder.HasValidPaths)
                .SelectMany(folder => withServer
                    ? new[] { (Path: folder.PcFolder!, Place: RootPlace.WorkingFolders), (Path: folder.ServerFolder!, Place: RootPlace.Server) }
                    : [(Path: folder.PcFolder!, Place: RootPlace.WorkingFolders)]));
        await Task.WhenAll(roots.Select(root => round.IsRootReachableAsync(root.Path, root.Place))).ConfigureAwait(false);

        var results = new List<FileCheckResult>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(index + 1);

            var item = items[index];
            try
            {
                results.Add(await CheckFileAsync(item, state.Find(item.File.Id), withServer, round).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Whatever went wrong with this file (access denied, a damaged path …), the others are checked on.
                results.Add(new FileCheckResult
                {
                    File = item.File,
                    State = FileState.Error,
                    Detail = TextFormat.Format(Strings.Check_Error, ex.Message),
                    ErrorMessage = ex.Message,
                });
            }
        }

        var folderResults = new List<FolderCheckResult>(folders.Count);
        for (var index = 0; index < folders.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(items.Count + index + 1);

            var folder = folders[index];
            try
            {
                folderResults.Add(await CheckFolderAsync(folder, state.FindFolder(folder.Folder.Id), withServer, round, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Whatever went wrong with this folder, the others are checked on.
                folderResults.Add(FolderFailed(folder, ex.Message));
            }
        }

        return new CheckRoundResult
        {
            Results = results,
            Folders = folderResults,
            UnavailableRoots = round.UnavailableRoots(),
            FolderLinks = FolderLinksOf(items, results, folders, folderResults),
            Unmanaged = UnmanagedFolders(round, items),
            LeftoverTemps = round.LeftoverTemps(Clock.GetUtcNow().UtcDateTime),
        };
    }

    private async Task<FileCheckResult> CheckFileAsync(CheckItem item, FileSyncState? state, bool withServer, ReadRound round)
    {
        if (!item.HasValidPaths)
            return new FileCheckResult { File = item.File, State = FileState.Error, Detail = Strings.Check_FoldersInvalid, ErrorMessage = Strings.Check_FoldersInvalid };

        var baseline = state?.HasBase == true ? state : null;
        var working = await ReadWorkingAsync(item, baseline, round).ConfigureAwait(false);
        var server = withServer ? await ReadServerAsync(item, baseline, round).ConfigureAwait(false) : null;
        var fileState = Decide(working, server, baseline is not null);
        var links = new List<LinkedFolder>(working.Links);
        if (server is { BackupIsLink: true })
            links.Insert(0, new LinkedFolder(FolderKind.ServerBackup, item.ServerBackupFolder!));

        return new FileCheckResult
        {
            File = item.File,
            State = fileState,
            Detail = Join(Describe(fileState, item, working, server)),
            LinkedFolders = links,
            ServerChecked = server is { Unavailable: false },
            WorkingChecked = !working.Unavailable,
            WorkingExists = working.Exists,
            PcModified = working.Modified,
            ServerModified = server?.Modified,
            ServerLock = server?.Lock,
            WorkingLock = working.Lock,
            CurrentLock = working.CurrentLock,
            CurrentModified = working.CurrentModified,
            ServerLastWriteUtc = server is { Exists: true } ? server.Facts.LastWriteTimeUtc : null,
            PcVersion = working.Version,
            ServerVersion = server?.Version,
        };
    }

    /// <summary>The status by the order of docs/rozbor_m2.md, 3.1: the first condition that holds.</summary>
    private static FileState Decide(WorkingPart working, ServerPart? server, bool hasBase)
    {
        if (working.Unavailable)
            return FileState.WorkingFoldersUnavailable;
        if (working.LinkLeadsNowhere)
            return FileState.Error;

        if (server is null)
        {
            if (!hasBase)
                return FileState.NotDownloaded;
            return working.Exists ? FileState.NotChecked : FileState.PcFileMissing;
        }

        if (server.Unavailable)
            return FileState.ServerUnavailable;
        if (server.MainFolderMissing)
            return FileState.ServerFileMissing;
        if (!server.Exists)
            return !hasBase && working.Exists ? FileState.NewOnPc : FileState.ServerFileMissing;
        if (server.Lock is not null)
            return FileState.Locked;
        if (!hasBase)
            return FileState.NotDownloaded;
        if (!working.Exists)
            return FileState.PcFileMissing;
        if (server.Modified == true && working.Modified == true)
            return FileState.Conflict;
        if (server.Modified == true)
            return FileState.ChangedOnServer;
        return working.Modified == true ? FileState.ModifiedOnPc : FileState.Ok;
    }

    // ------------------------------------------------------------------ Working folders

    private async Task<WorkingPart> ReadWorkingAsync(CheckItem item, FileSyncState? baseline, ReadRound round)
    {
        const RootPlace place = RootPlace.WorkingFolders;
        var folder = item.WorkingFolder!;

        if (!await round.IsRootReachableAsync(folder, place).ConfigureAwait(false))
            return WorkingPart.NotAnswering(round.StoppedAnswering(folder, place));

        try
        {
            var links = await ReadLinksAsync(item, round).ConfigureAwait(false);
            var folderState = await round.ProbeFolderAsync(folder).ConfigureAwait(false);
            if (folderState == DirectoryState.Unavailable)
                return WorkingPart.NotAnswering(stoppedAnswering: false);

            var part = new WorkingPart { FolderMissing = folderState == DirectoryState.Missing, Links = links };
            if (!part.FolderMissing)
            {
                if (await ListWorkingAsync(folder, links, round).ConfigureAwait(false) is not { } listing)
                    return new WorkingPart { LinkLeadsNowhere = true, Links = links };

                var facts = await round.ReadAsync(folder, place, () => Reader.ReadFacts(item.WorkingFile!)).ConfigureAwait(false);
                part.Exists = facts.Exists;
                part.Lock = await ReadLockAsync(listing, item.FileName, place, round).ConfigureAwait(false);
                if (facts.Exists)
                {
                    part.Version = await ReadSubjectAsync(item.WorkingFile!, facts, folder, place, round).ConfigureAwait(false);
                    if (baseline is not null)
                        part.Modified = await IsModifiedAsync(item.WorkingFile!, facts, baseline.PcLength, baseline.PcLastWriteUtc, baseline.BaseHash!, place, round).ConfigureAwait(false);
                }
            }

            await ReadCurrentAsync(item, baseline, round, part).ConfigureAwait(false);
            return part;
        }
        catch (NoAnswerException)
        {
            return WorkingPart.NotAnswering(stoppedAnswering: true);
        }
    }

    /// <summary>The copy in Current is not meant to be edited: only its lock and whether it differs from the baseline.</summary>
    private async Task ReadCurrentAsync(CheckItem item, FileSyncState? baseline, ReadRound round, WorkingPart part)
    {
        const RootPlace place = RootPlace.WorkingFolders;
        var folder = item.CurrentFolder!;
        if (await round.ProbeFolderAsync(folder).ConfigureAwait(false) != DirectoryState.Exists)
            return;

        // Behind a link that leads nowhere there is no copy; the sentence about the link says the rest.
        if (await ListWorkingAsync(folder, part.Links, round).ConfigureAwait(false) is not { } listing)
            return;

        part.CurrentLock = await ReadLockAsync(listing, item.FileName, place, round).ConfigureAwait(false);
        if (baseline is null)
            return;

        var facts = await round.ReadAsync(folder, place, () => Reader.ReadFacts(item.CurrentFile!)).ConfigureAwait(false);
        if (facts.Exists)
            part.CurrentModified = await IsModifiedAsync(item.CurrentFile!, facts, baseline.CurrentLength, baseline.CurrentLastWriteUtc, baseline.BaseHash!, place, round).ConfigureAwait(false);
    }

    /// <summary>The working folders of the group in whose place is a link (docs/rozbor_m4b.md, 3.1), all asked at once and only once per round.</summary>
    private static async Task<IReadOnlyList<LinkedFolder>> ReadLinksAsync(CheckItem item, ReadRound round)
    {
        LinkedFolder[] folders =
        [
            new(FolderKind.Current, item.CurrentFolder!),
            new(FolderKind.Working, item.WorkingFolder!),
            new(FolderKind.Backup, item.BackupFolder!),
            new(FolderKind.Archive, item.ArchiveFolder!),
        ];
        var isLink = await Task.WhenAll(folders.Select(folder => round.IsLinkAsync(folder.Path, RootPlace.WorkingFolders))).ConfigureAwait(false);
        return folders.Where((_, index) => isLink[index]).ToList();
    }

    /// <summary>The listing of Working or Current, or null when it is a link that leads nowhere: the reason is the link, not the message of Windows.</summary>
    private static async Task<FolderListing?> ListWorkingAsync(string folder, IReadOnlyList<LinkedFolder> links, ReadRound round)
    {
        try
        {
            return await round.ListAsync(folder, RootPlace.WorkingFolders).ConfigureAwait(false);
        }
        catch (IOException) when (links.Any(link => link.Path == folder))
        {
            return null;
        }
    }

    /// <summary>
    /// Same size and a time within 2 s of the baseline → unchanged without a hash (reference); otherwise the SHA-256
    /// decides, so another precision of the time on the NAS never makes a copy modified (docs/rozbor_m2.md, 2.3).
    /// </summary>
    private async Task<bool> IsModifiedAsync(string path, FileFacts facts, long? recordedLength, DateTime? recordedUtc, string baseHash, RootPlace place, ReadRound round)
    {
        if (recordedLength == facts.Length && recordedUtc is { } recorded && FileOps.TimesEqual(recorded, facts.LastWriteTimeUtc))
            return false;

        var hash = await round.ReadAsync(path, place, () => Reader.ComputeHash(path)).ConfigureAwait(false);
        return !string.Equals(hash, baseHash, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ Server

    private async Task<ServerPart> ReadServerAsync(CheckItem item, FileSyncState? baseline, ReadRound round)
    {
        const RootPlace place = RootPlace.Server;
        var folder = item.ServerFolder!;

        if (!await round.IsRootReachableAsync(folder, place).ConfigureAwait(false))
            return ServerPart.NotAnswering(round.StoppedAnswering(folder, place));

        try
        {
            var folderState = await round.ProbeFolderAsync(folder).ConfigureAwait(false);
            if (folderState == DirectoryState.Unavailable)
                return ServerPart.NotAnswering(stoppedAnswering: false);
            if (folderState == DirectoryState.Missing)
                return new ServerPart { MainFolderMissing = true };

            var listing = await round.ListAsync(folder, place).ConfigureAwait(false);
            var facts = await round.ReadAsync(folder, place, () => Reader.ReadFacts(item.ServerFile!)).ConfigureAwait(false);
            var part = new ServerPart
            {
                Exists = facts.Exists,
                Facts = facts,
                Lock = await ReadLockAsync(listing, item.FileName, place, round).ConfigureAwait(false),
                BackupIsLink = await round.IsLinkAsync(item.ServerBackupFolder!, place).ConfigureAwait(false),
            };

            if (facts.Exists)
            {
                part.Version = await ReadSubjectAsync(item.ServerFile!, facts, folder, place, round).ConfigureAwait(false);
                if (baseline is not null)
                {
                    part.Modified = !(baseline.ServerLength == facts.Length
                        && baseline.ServerLastWriteUtc is { } recorded
                        && FileOps.TimesEqual(recorded, facts.LastWriteTimeUtc));
                }
            }

            return part;
        }
        catch (NoAnswerException)
        {
            return ServerPart.NotAnswering(stoppedAnswering: true);
        }
    }

    /// <summary>
    /// The Subject of the document: read only when the size or the time of the document changed since the last read
    /// while the application runs, otherwise from the memory (docs/rozbor_m3.md, 22.4) – fewer reads over the VPN.
    /// A document without a Subject is remembered too; one that could not be read is not (22.8).
    /// </summary>
    private async Task<string?> ReadSubjectAsync(string path, FileFacts facts, string folder, RootPlace place, ReadRound round)
    {
        if (_subjects.TryGet(path, facts.Length, facts.LastWriteTimeUtc, out var remembered))
            return remembered;

        string? subject;
        try
        {
            subject = await round.ReadAsync(folder, place, () => Reader.ReadSubject(path)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (NoAnswerException or OperationCanceledException))
        {
            // Whatever is wrong with the document (not a ZIP, damaged, being saved, locked, gone), the version is only
            // not shown this time; the next check reads it again.
            return null;
        }

        _subjects.Remember(path, facts.Length, facts.LastWriteTimeUtc, subject);
        return subject;
    }

    // ------------------------------------------------------------------ Locks

    /// <summary>
    /// The lock of the document in the listing of its folder and who has it open. The content of the lock (who, which
    /// computer) is read only when the lock is new or its size or time changed since the last read while the application
    /// runs, otherwise it comes from the memory (docs/rozbor_m3.md, 22.4, variant A): the SMB client of Windows may keep
    /// a file it read open on the server for about 11 s, and LibreOffice on another computer then cannot delete its lock
    /// and create it again – it shows "Document Could Not Be Locked" (22.2, 22.5).
    /// </summary>
    private async Task<LockInfo?> ReadLockAsync(FolderListing listing, string fileName, RootPlace place, ReadRound round)
    {
        var found = LockDetector.Find(fileName, listing.Names);
        if (found is null)
            return null;

        var path = Path.Combine(listing.Folder, found.Name);
        var entry = listing.Find(found.Name)!;
        byte[]? content = null;
        if (_lockContents.TryGet(path, entry.Length, entry.LastWriteTimeUtc, out var remembered))
        {
            content = remembered;
        }
        else
        {
            try
            {
                content = await round.ReadAsync(listing.Folder, place, () => Reader.ReadLockFile(path)).ConfigureAwait(false);
                _lockContents.Remember(path, entry.Length, entry.LastWriteTimeUtc, content);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Being written or just deleted: the lock still counts with an unknown user (reference); the next check reads it again.
            }
        }

        return LockDetector.Parse(found.Application, path, content, entry.LastWriteTimeUtc.ToLocalTime());
    }

    // ------------------------------------------------------------------ Details

    private List<string> Describe(FileState state, CheckItem item, WorkingPart working, ServerPart? server)
    {
        var sentences = new List<string>();
        switch (state)
        {
            case FileState.Error:
                // Working is a link that leads nowhere: the sentence about the link is the reason.
                return sentences;

            case FileState.WorkingFoldersUnavailable:
                sentences.Add(working.StoppedAnswering
                    ? TextFormat.Format(Strings.Check_StoppedAnswering, item.WorkingRoot, Seconds(ReadTimeout))
                    : TextFormat.Format(item.WorkingFoldersOnNas ? Strings.Check_WorkingFoldersUnavailable_Nas : Strings.Check_WorkingFoldersUnavailable_Disk, item.WorkingRoot, Seconds(ProbeTimeout)));
                if (server is not null)
                    AddServerFacts(sentences, item, server);
                return sentences;

            case FileState.ServerUnavailable:
                sentences.Add(ServerNotAnswering(item, server!));
                AddNotUploadedChanges(sentences, working);
                break;

            case FileState.ServerFileMissing:
                sentences.Add(server!.MainFolderMissing
                    ? TextFormat.Format(Strings.Check_ServerMainFolderMissing, item.ServerFolder)
                    : Strings.Check_ServerFileMissing);
                AddNotUploadedChanges(sentences, working);
                break;

            case FileState.NewOnPc:
                sentences.Add(Strings.Check_NewOnPc);
                break;

            case FileState.Locked:
                AddLock(sentences, Strings.Check_ServerLocked, server!.Lock!);
                AddNotUploadedChanges(sentences, working);
                break;

            case FileState.NotDownloaded:
                sentences.Add(working.Exists ? Strings.Check_NotDownloaded_WorkingExists : Strings.Check_NotDownloaded);
                AddFolderNotCreated(sentences, item, working);
                break;

            case FileState.PcFileMissing:
                sentences.Add(Strings.Check_PcFileMissing);
                AddFolderNotCreated(sentences, item, working);
                break;

            case FileState.Conflict:
                sentences.Add(TextFormat.Format(Strings.Check_Conflict, LocalTime(server!.Facts.LastWriteTimeUtc)));
                break;

            case FileState.ChangedOnServer:
                sentences.Add(TextFormat.Format(Strings.Check_ChangedOnServer, LocalTime(server!.Facts.LastWriteTimeUtc)));
                break;

            case FileState.ModifiedOnPc:
                sentences.Add(Strings.Check_ModifiedOnPc);
                break;

            case FileState.Ok:
                sentences.Add(Strings.Check_Ok);
                break;

            default:
                sentences.Add(working.Modified == true ? Strings.Check_ModifiedNotChecked : Strings.Check_NotChecked);
                break;
        }

        if (working.Lock is not null)
            AddLock(sentences, Strings.Check_WorkingLocked, working.Lock);
        if (working.CurrentModified)
            sentences.Add(TextFormat.Format(Strings.Check_CurrentModified, item.Names.Current.Trim(), item.Names.Backup.Trim()));
        if (working.CurrentLock is not null)
        {
            sentences.Add(TextFormat.Format(Strings.Check_CurrentLocked, item.Names.Current.Trim(), working.CurrentLock.Describe()));
            AddAdvice(sentences, working.CurrentLock);
        }

        return sentences;
    }

    /// <summary>What is known about the server when the working folders do not answer.</summary>
    private void AddServerFacts(List<string> sentences, CheckItem item, ServerPart server)
    {
        if (server.Unavailable)
            sentences.Add(ServerNotAnswering(item, server));
        else if (server.MainFolderMissing)
            sentences.Add(TextFormat.Format(Strings.Check_ServerMainFolderMissing, item.ServerFolder));
        else if (!server.Exists)
            sentences.Add(Strings.Check_ServerFileMissing);
        else if (server.Lock is not null)
            AddLock(sentences, Strings.Check_ServerLocked, server.Lock);
        else if (server.Modified == true)
            sentences.Add(TextFormat.Format(Strings.Check_ChangedOnServer, LocalTime(server.Facts.LastWriteTimeUtc)));
    }

    private string ServerNotAnswering(CheckItem item, ServerPart server) => server.StoppedAnswering
        ? TextFormat.Format(Strings.Check_StoppedAnswering, item.ServerFolder, Seconds(ReadTimeout))
        : TextFormat.Format(Strings.Check_ServerUnavailable, Seconds(ProbeTimeout));

    private static void AddNotUploadedChanges(List<string> sentences, WorkingPart working)
    {
        if (working.Modified == true)
            sentences.Add(Strings.Check_NotUploadedChanges);
    }

    private static void AddFolderNotCreated(List<string> sentences, CheckItem item, WorkingPart working)
    {
        if (working.FolderMissing)
            sentences.Add(TextFormat.Format(Strings.Check_FolderNotCreatedYet, item.WorkingFolder));
    }

    private void AddLock(List<string> sentences, string sentence, LockInfo lockInfo)
    {
        sentences.Add(TextFormat.Format(sentence, lockInfo.Describe()));
        AddAdvice(sentences, lockInfo);
    }

    private void AddAdvice(List<string> sentences, LockInfo lockInfo)
    {
        if (lockInfo.StaleAdvice(Processes, Clock.GetLocalNow().DateTime) is { } advice)
            sentences.Add(advice);
    }

    /// <summary>The folder is a link and nothing is written there (CLAUDE.md, rule 10): for the details and the windows.</summary>
    private static string IsLinkSentence(string folder) => TextFormat.Format(Strings.Check_FolderIsLink, folder);

    private static string LocalTime(DateTime utc) => utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private static string Join(List<string> sentences) => string.Join(" ", sentences);

    // ------------------------------------------------------------------ Parts and the round

    /// <summary>What the check found in the working folders: the working copy and the copy in Current.</summary>
    private sealed class WorkingPart
    {
        public bool Unavailable { get; init; }

        public bool StoppedAnswering { get; init; }

        public bool FolderMissing { get; init; }

        /// <summary>Working is a link that leads nowhere: what was in it is not known.</summary>
        public bool LinkLeadsNowhere { get; init; }

        /// <summary>The working folders of the group in whose place is a link.</summary>
        public IReadOnlyList<LinkedFolder> Links { get; init; } = [];

        public bool Exists { get; set; }

        public bool? Modified { get; set; }

        public string? Version { get; set; }

        public LockInfo? Lock { get; set; }

        public bool CurrentModified { get; set; }

        public LockInfo? CurrentLock { get; set; }

        public static WorkingPart NotAnswering(bool stoppedAnswering) => new() { Unavailable = true, StoppedAnswering = stoppedAnswering };
    }

    /// <summary>What the check found on the server.</summary>
    private sealed class ServerPart
    {
        public bool Unavailable { get; init; }

        public bool StoppedAnswering { get; init; }

        public bool MainFolderMissing { get; init; }

        public bool Exists { get; init; }

        public FileFacts Facts { get; init; }

        public bool? Modified { get; set; }

        public string? Version { get; set; }

        public LockInfo? Lock { get; init; }

        /// <summary>A link is in place of the folder Backup on the server.</summary>
        public bool BackupIsLink { get; init; }

        public static ServerPart NotAnswering(bool stoppedAnswering) => new() { Unavailable = true, StoppedAnswering = stoppedAnswering };
    }

    /// <summary>The links in place of the folders of the groups and of the managed folders for the log, each path once.</summary>
    private static List<FolderLink> FolderLinksOf(IReadOnlyList<CheckItem> items, IReadOnlyList<FileCheckResult> results, IReadOnlyList<FolderCheckItem> folders, IReadOnlyList<FolderCheckResult> folderResults) =>
        items.Zip(results).SelectMany(pair => pair.Second.LinkedFolders.Select(link => new FolderLink(pair.First.GroupName, link.Path)))
            .Concat(folders.Zip(folderResults).SelectMany(pair => new[] { pair.Second.ServerLink, pair.Second.PcLink }.OfType<string>().Select(path => new FolderLink(pair.First.Name, path))))
            .DistinctBy(link => link.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Unmanaged files of the folders Current and Working that were listed in this round, group by group.</summary>
    private static IReadOnlyList<UnmanagedFolder> UnmanagedFolders(ReadRound round, IReadOnlyList<CheckItem> items)
    {
        var found = new List<UnmanagedFolder>();
        foreach (var item in items.Where(item => item.HasValidPaths).DistinctBy(item => item.Group))
        {
            var managed = item.Group.Files.Select(file => file.FileName).ToList();
            foreach (var (folder, name) in new[] { (item.CurrentFolder!, item.Names.Current), (item.WorkingFolder!, item.Names.Working) })
            {
                if (round.FinishedListing(folder) is not { } listing)
                    continue;

                var files = listing.Unmanaged(managed);
                if (files.Count > 0)
                    found.Add(new UnmanagedFolder(item.GroupName, name.Trim(), folder, files));
            }
        }
        return found;
    }
}
