// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The check of the managed folders (docs/rozbor_m3b.md, 4 and 5), in the same round as the files: the tree on the PC
/// (in the temporary mode on the NAS) and with Check server the tree on the server, folder by folder with the limits of
/// the round; then each file by <see cref="FolderComparer"/>. The server is compared by the listings only – the content
/// of its files is never read; the SHA-256 of a copy on the PC only when its size or time differs from its baseline.
/// Nothing is written anywhere, not even state.json.
/// </summary>
public sealed partial class ServerSyncService
{
    private async Task<FolderCheckResult> CheckFolderAsync(FolderCheckItem item, FolderSyncState? state, bool withServer, ReadRound round, CancellationToken cancellationToken)
    {
        if (!item.HasValidPaths)
            return new FolderCheckResult { Folder = item.Folder, State = ManagedFolderState.Error, Detail = Strings.Check_FoldersInvalid, ErrorMessage = Strings.Check_FoldersInvalid };

        var pc = await ReadTreeAsync(item.PcFolder!, mainFolder: null, RootPlace.WorkingFolders, round, cancellationToken).ConfigureAwait(false);
        if (pc.Unavailable)
            return PcUnavailable(item, pc.StoppedAnswering);
        if (pc.Tree is null)
            return FolderFailed(item, pc.Error, pcLink: pc.Link);

        try
        {
            if (!withServer)
                return await CompareLocalAsync(item, state, pc, round, cancellationToken).ConfigureAwait(false);

            var server = await ReadTreeAsync(item.ServerFolder!, item.ServerMainFolder, RootPlace.Server, round, cancellationToken).ConfigureAwait(false);
            if (server.Unavailable)
                return ServerUnavailable(item, server.StoppedAnswering, pc.Link);
            if (server.MainFolderMissing)
                return ServerFolderMissing(item, pc.Link, mainFolder: true);
            if (server.Tree is null)
                return FolderFailed(item, server.Error, pc.Link, server.Link);
            if (server.Tree.Missing)
                return ServerFolderMissing(item, pc.Link, mainFolder: false);

            return await CompareAsync(item, state, server, pc, round, cancellationToken).ConfigureAwait(false);
        }
        catch (NoAnswerException)
        {
            // A SHA-256 on the PC or a lock did not answer: its root is unavailable for the rest of the round.
            return round.StoppedAnswering(item.PcFolder!, RootPlace.WorkingFolders)
                ? PcUnavailable(item, stoppedAnswering: true)
                : ServerUnavailable(item, stoppedAnswering: true, pc.Link);
        }
    }

    /// <summary>
    /// The tree of one side: the root once per round, the main folder and the managed folder with the probe limit, then
    /// the listings with the read limit. A listing that does not answer makes the whole side unavailable – no half tree.
    /// A link in place of the managed folder is read through (docs/rozbor_m4b.md, 3.1).
    /// </summary>
    private static async Task<TreeSide> ReadTreeAsync(string folder, string? mainFolder, RootPlace place, ReadRound round, CancellationToken cancellationToken)
    {
        if (!await round.IsRootReachableAsync(folder, place).ConfigureAwait(false))
            return TreeSide.NotAnswering(round.StoppedAnswering(folder, place));

        string? link = null;
        try
        {
            if (mainFolder is not null)
            {
                var main = await round.ProbeFolderAsync(mainFolder).ConfigureAwait(false);
                if (main == DirectoryState.Unavailable)
                    return TreeSide.NotAnswering(stoppedAnswering: false);
                if (main == DirectoryState.Missing)
                    return new TreeSide { MainFolderMissing = true };
            }

            var folderState = await round.ProbeFolderAsync(folder).ConfigureAwait(false);
            if (folderState == DirectoryState.Unavailable)
                return TreeSide.NotAnswering(stoppedAnswering: false);
            if (folderState == DirectoryState.Missing)
                return new TreeSide { Tree = FolderTree.MissingFolder(folder) };

            link = await round.IsLinkAsync(folder, place).ConfigureAwait(false) ? folder : null;
            if (link is not null && !await CanBeListedAsync(folder, place, round).ConfigureAwait(false))
                return new TreeSide { Link = link };

            var tree = await FolderTree.ReadAsync(folder, path => round.ListDirectoryAsync(path, place), cancellationToken).ConfigureAwait(false);
            return new TreeSide { Tree = tree, Link = link };
        }
        catch (NoAnswerException)
        {
            return TreeSide.NotAnswering(stoppedAnswering: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Access denied, a folder deleted meanwhile …: the folder gets the status Error, its files are not compared.
            return new TreeSide { Error = ex.Message, Link = link };
        }
    }

    /// <summary>False when the link in place of the managed folder leads nowhere: the reason is the link, not the message of Windows. The walk uses the same listing.</summary>
    private static async Task<bool> CanBeListedAsync(string folder, RootPlace place, ReadRound round)
    {
        try
        {
            await round.ListDirectoryAsync(folder, place).ConfigureAwait(false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private async Task<FolderCheckResult> CompareAsync(FolderCheckItem item, FolderSyncState? state, TreeSide serverSide, TreeSide pcSide, ReadRound round, CancellationToken cancellationToken)
    {
        var server = serverSide.Tree!;
        var pc = pcSide.Tree!;
        var files = new List<FolderFileResult>();
        foreach (var path in server.Files.Keys.Union(pc.Files.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            files.Add(await CompareFileAsync(item, path, state?.Find(path), server, pc, round).ConfigureAwait(false));
        }

        return new FolderCheckResult
        {
            Folder = item.Folder,
            State = FolderComparer.Summarize(files.Select(file => file.State)),
            ServerChecked = true,
            ServerLink = serverSide.Link,
            PcLink = pcSide.Link,
            Files = files,
            SkippedPaths = FolderCheckResult.FolderSet(server.Skipped.Concat(pc.Skipped)),
            Links = LinksOf(server).Concat(LinksOf(pc)).ToList(),
            InvalidNames = server.InvalidNames.Concat(pc.InvalidNames).ToList(),
            ServerFolders = FolderCheckResult.FolderSet(server.Folders),
            PcFolders = FolderCheckResult.FolderSet(pc.Folders),
            PcFolderMissing = pc.Missing,
        };
    }

    private async Task<FolderFileResult> CompareFileAsync(FolderCheckItem item, string path, FolderFileBaseline? baseline, FolderTree server, FolderTree pc, ReadRound round)
    {
        var onServer = server.Find(path);
        var onPc = pc.Find(path);
        if (TransferRules.ReasonOf(path) is { } reason)
            return NotTransferred(path, onServer, onPc, FolderComparer.Compare(onServer?.Entry, onPc?.Entry, baseline, pcHash: null), reason);
        if (onServer is null && server.SkippedOnTheWayTo(path) is { } skippedOnServer)
            return NotKnown(item, path, new SkippedItem(FolderPlace.Server, server.FullPath(skippedOnServer)), onServer, onPc, baseline);
        if (onPc is null && pc.SkippedOnTheWayTo(path) is { } skippedOnPc)
            return NotKnown(item, path, new SkippedItem(FolderPlace.Pc, pc.FullPath(skippedOnPc)), onServer, onPc, baseline);

        var (hash, error) = await PcHashAsync(pc, onPc, baseline, round).ConfigureAwait(false);
        if (error is not null)
            return FileFailed(path, onServer, onPc, baseline, error);

        var comparison = FolderComparer.Compare(onServer?.Entry, onPc?.Entry, baseline, hash);
        var serverLock = onServer is null ? null : await ReadTreeLockAsync(server, onServer, RootPlace.Server, round).ConfigureAwait(false);
        var pcLock = onPc is null ? null : await ReadTreeLockAsync(pc, onPc, RootPlace.WorkingFolders, round).ConfigureAwait(false);

        return new FolderFileResult
        {
            RelativePath = path,
            State = serverLock is not null || pcLock is not null ? FolderFileState.Locked : comparison.State,
            Comparison = comparison.State,
            Server = onServer?.Entry,
            Pc = onPc?.Entry,
            HasBaseline = comparison.HasBaseline,
            NeedsBaseline = comparison.NeedsBaseline,
            ChangedOnOtherSide = comparison.ChangedOnOtherSide,
            ServerLock = serverLock,
            PcLock = pcLock,
            Detail = DescribeFolderFile(item, comparison, serverLock, pcLock),
        };
    }

    /// <summary>The check on the PC only (4.6): the tree on the PC against the baselines; the server is not read and no lock either.</summary>
    private async Task<FolderCheckResult> CompareLocalAsync(FolderCheckItem item, FolderSyncState? state, TreeSide pcSide, ReadRound round, CancellationToken cancellationToken)
    {
        var pc = pcSide.Tree!;
        var baselines = state?.Files.Where(pair => pair.Value.IsComplete).Select(pair => pair.Key) ?? [];
        var files = new List<FolderFileResult>();
        foreach (var path in pc.Files.Keys.Union(baselines, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var onPc = pc.Find(path);
            var baseline = state?.Find(path);
            if (TransferRules.ReasonOf(path) is { } reason)
            {
                files.Add(NotTransferred(path, onServer: null, onPc, FolderComparer.CompareLocal(onPc?.Entry, baseline, pcHash: null), reason));
                continue;
            }

            if (onPc is null && pc.SkippedOnTheWayTo(path) is { } skipped)
            {
                files.Add(NotKnown(item, path, new SkippedItem(FolderPlace.Pc, pc.FullPath(skipped)), onServer: null, onPc, baseline));
                continue;
            }

            var (hash, error) = await PcHashAsync(pc, onPc, baseline, round).ConfigureAwait(false);
            if (error is not null)
            {
                files.Add(FileFailed(path, onServer: null, onPc, baseline, error));
                continue;
            }

            var comparison = FolderComparer.CompareLocal(onPc?.Entry, baseline, hash);
            files.Add(new FolderFileResult
            {
                RelativePath = path,
                State = comparison.State,
                Comparison = comparison.State,
                Pc = onPc?.Entry,
                HasBaseline = comparison.HasBaseline,
            });
        }

        return new FolderCheckResult
        {
            Folder = item.Folder,
            State = FolderComparer.SummarizeLocal(files.Select(file => file.State)),
            PcLink = pcSide.Link,
            Files = files,
            SkippedPaths = pc.Skipped,
            Links = LinksOf(pc).ToList(),
            InvalidNames = pc.InvalidNames,
            PcFolders = FolderCheckResult.FolderSet(pc.Folders),
            PcFolderMissing = pc.Missing,
        };
    }

    /// <summary>
    /// The SHA-256 of the copy on the PC when its size or time differs from its baseline (in the temporary mode a read on
    /// the NAS with the read limit). An error of the read is the error of this file; no answer ends the folder.
    /// </summary>
    private async Task<(string? Hash, string? Error)> PcHashAsync(FolderTree pc, TreeFile? onPc, FolderFileBaseline? baseline, ReadRound round)
    {
        if (!FolderComparer.NeedsPcHash(onPc?.Entry, baseline))
            return (null, null);

        var path = pc.FullPath(onPc!.RelativePath);
        try
        {
            return (await round.ReadAsync(path, RootPlace.WorkingFolders, () => Reader.ComputeHash(path)).ConfigureAwait(false), null);
        }
        catch (Exception ex) when (ex is not (NoAnswerException or OperationCanceledException))
        {
            return (null, ex.Message);
        }
    }

    /// <summary>The lock of the file in the listing of its folder (read with the memory of the locks, as for the managed files).</summary>
    private Task<LockInfo?> ReadTreeLockAsync(FolderTree tree, TreeFile file, RootPlace place, ReadRound round) =>
        tree.ListingOf(file.RelativeFolder) is { } listing
            ? ReadLockAsync(listing, file.Name, place, round)
            : Task.FromResult<LockInfo?>(null);

    private static FolderFileResult FileFailed(string path, TreeFile? onServer, TreeFile? onPc, FolderFileBaseline? baseline, string error) => new()
    {
        RelativePath = path,
        State = FolderFileState.Error,
        Comparison = FolderFileState.Error,
        Server = onServer?.Entry,
        Pc = onPc?.Entry,
        HasBaseline = baseline is not null,
        Detail = TextFormat.Format(Strings.Check_Error, error),
        ErrorMessage = error,
    };

    /// <summary>
    /// A file that is never transferred (CLAUDE.md, rule 11): shown with the reason, the comparison is only by the listings.
    /// The windows of the download and the upload show it where it would otherwise be transferred.
    /// </summary>
    private static FolderFileResult NotTransferred(string path, TreeFile? onServer, TreeFile? onPc, FolderComparison comparison, string reason) => new()
    {
        RelativePath = path,
        State = FolderFileState.NotTransferred,
        Comparison = comparison.State,
        Server = onServer?.Entry,
        Pc = onPc?.Entry,
        HasBaseline = comparison.HasBaseline,
        Detail = reason,
    };

    /// <summary>
    /// A file of one side with a link, a hidden or a system item in its way on the other one: whether it is there is not
    /// known and nothing may be written there (docs/rozbor_m4b.md, 3.1).
    /// </summary>
    private static FolderFileResult NotKnown(FolderCheckItem item, string path, SkippedItem skipped, TreeFile? onServer, TreeFile? onPc, FolderFileBaseline? baseline) => new()
    {
        RelativePath = path,
        State = FolderFileState.Error,
        Comparison = FolderFileState.Error,
        Server = onServer?.Entry,
        Pc = onPc?.Entry,
        HasBaseline = baseline is not null,
        InTheWay = skipped,
        Detail = TextFormat.Format(
            skipped.Place == FolderPlace.Server ? Strings.FolderFile_SkippedOnServer
                : item.WorkingFoldersOnNas ? Strings.FolderFile_SkippedOnPc_OnNas : Strings.FolderFile_SkippedOnPc,
            skipped.Path),
    };

    private static IEnumerable<string> LinksOf(FolderTree tree) => tree.Links.Select(tree.FullPath);

    // ------------------------------------------------------------------ Details

    /// <summary>Who has the file open (on the server, on the PC), then what the comparison says (also under a lock, 4.4).</summary>
    private string DescribeFolderFile(FolderCheckItem item, FolderComparison comparison, LockInfo? serverLock, LockInfo? pcLock)
    {
        var onNas = item.WorkingFoldersOnNas;
        var sentences = new List<string>();
        if (serverLock is not null)
            AddLock(sentences, Strings.Check_ServerLocked, serverLock);
        if (pcLock is not null)
            AddLock(sentences, onNas ? Strings.FolderFile_InUseOnPc_OnNas : Strings.FolderFile_InUseOnPc, pcLock);

        sentences.Add(comparison.State switch
        {
            // Made the same by hand after changes on both sides: like without a baseline, the next operation saves it.
            FolderFileState.Unchanged when comparison.HasBaseline && !(comparison.ServerChanged && comparison.PcChanged) => onNas ? Strings.FolderFile_Unchanged_OnNas : Strings.FolderFile_Unchanged,
            FolderFileState.Unchanged => onNas ? Strings.FolderFile_UnchangedNoBaseline_OnNas : Strings.FolderFile_UnchangedNoBaseline,
            FolderFileState.NewOnServer => onNas ? Strings.FolderFile_NewOnServer_OnNas : Strings.FolderFile_NewOnServer,
            FolderFileState.NewOnPc => onNas ? Strings.FolderFile_NewOnPc_OnNas : Strings.FolderFile_NewOnPc,
            FolderFileState.ChangedOnServer => onNas ? Strings.FolderFile_ChangedOnServer_OnNas : Strings.FolderFile_ChangedOnServer,
            FolderFileState.ChangedOnPc => onNas ? Strings.FolderFile_ChangedOnPc_OnNas : Strings.FolderFile_ChangedOnPc,
            FolderFileState.Conflict when comparison.HasBaseline => onNas ? Strings.FolderFile_Conflict_OnNas : Strings.FolderFile_Conflict,
            FolderFileState.Conflict => onNas ? Strings.FolderFile_ConflictNoBaseline_OnNas : Strings.FolderFile_ConflictNoBaseline,
            FolderFileState.NotCompared => onNas ? Strings.FolderFile_NotCompared_OnNas : Strings.FolderFile_NotCompared,
            FolderFileState.DeletedOnServer => onNas ? Strings.FolderFile_DeletedOnServer_OnNas : Strings.FolderFile_DeletedOnServer,
            FolderFileState.DeletedOnPc => onNas ? Strings.FolderFile_DeletedOnPc_OnNas : Strings.FolderFile_DeletedOnPc,
            _ => string.Empty,
        });
        if (comparison.ChangedOnOtherSide)
            sentences.Add(Strings.FolderFile_ChangedOnOtherSide);

        return Join(sentences.Where(sentence => sentence.Length > 0).ToList());
    }

    private FolderCheckResult PcUnavailable(FolderCheckItem item, bool stoppedAnswering) => new()
    {
        Folder = item.Folder,
        State = ManagedFolderState.WorkingFoldersUnavailable,
        Detail = stoppedAnswering
            ? TextFormat.Format(Strings.Check_StoppedAnswering, item.WorkingRoot, Seconds(ReadTimeout))
            : TextFormat.Format(item.WorkingFoldersOnNas ? Strings.Check_WorkingFoldersUnavailable_Nas : Strings.Check_WorkingFoldersUnavailable_Disk, item.WorkingRoot, Seconds(ProbeTimeout)),
    };

    private FolderCheckResult ServerUnavailable(FolderCheckItem item, bool stoppedAnswering, string? pcLink) => new()
    {
        Folder = item.Folder,
        State = ManagedFolderState.ServerUnavailable,
        PcLink = pcLink,
        Detail = stoppedAnswering
            ? TextFormat.Format(Strings.Check_StoppedAnswering, item.ServerFolder, Seconds(ReadTimeout))
            : TextFormat.Format(Strings.Check_ServerUnavailable, Seconds(ProbeTimeout)),
    };

    /// <summary>The managed folder or the whole main folder of the group is missing on the server.</summary>
    private static FolderCheckResult ServerFolderMissing(FolderCheckItem item, string? pcLink, bool mainFolder) => new()
    {
        Folder = item.Folder,
        State = ManagedFolderState.ServerFolderMissing,
        MainFolderMissing = mainFolder,
        PcLink = pcLink,
        Detail = mainFolder
            ? TextFormat.Format(Strings.Check_ServerMainFolderMissing, item.ServerMainFolder)
            : TextFormat.Format(Strings.Check_ManagedFolderMissing, item.Name),
    };

    /// <summary>The status Error; without a message when the link in place of the folder leads nowhere, its sentence is the reason.</summary>
    private static FolderCheckResult FolderFailed(FolderCheckItem item, string? error, string? pcLink = null, string? serverLink = null) => new()
    {
        Folder = item.Folder,
        State = ManagedFolderState.Error,
        PcLink = pcLink,
        ServerLink = serverLink,
        Detail = error is null ? string.Empty : TextFormat.Format(Strings.Check_Error, error),
        ErrorMessage = error,
    };

    /// <summary>What the check found on one side of a managed folder.</summary>
    private sealed class TreeSide
    {
        public bool Unavailable { get; init; }

        public bool StoppedAnswering { get; init; }

        /// <summary>The main folder of the group is missing on the server.</summary>
        public bool MainFolderMissing { get; init; }

        /// <summary>A listing failed otherwise than by its limit.</summary>
        public string? Error { get; init; }

        /// <summary>The managed folder when a link is in its place; without <see cref="Tree"/> and <see cref="Error"/> it leads nowhere.</summary>
        public string? Link { get; init; }

        /// <summary>
        /// The tree; empty (<see cref="FolderTree.Missing"/>) when the managed folder does not exist on this side, null when it
        /// could not be read.
        /// </summary>
        public FolderTree? Tree { get; init; }

        public static TreeSide NotAnswering(bool stoppedAnswering) => new() { Unavailable = true, StoppedAnswering = stoppedAnswering };
    }
}
