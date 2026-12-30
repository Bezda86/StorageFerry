// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;
using StorageFerry.Localization;

namespace StorageFerry.Core.Models;

/// <summary>
/// Status of a file in a managed folder (docs/rozbor_m3b.md, 5.1). "PC" in the names means the working folders, which lie
/// on the NAS in the temporary mode – the texts follow the place, the names stay.
/// </summary>
public enum FolderFileState
{
    /// <summary>The same on both sides; without a baseline the same size and time (takeover, 4.5).</summary>
    Unchanged,

    NewOnServer,

    NewOnPc,

    ChangedOnServer,

    ChangedOnPc,

    /// <summary>Changed on both sides (or different without a baseline): StorageFerry overwrites neither copy (9.1).</summary>
    Conflict,

    /// <summary>The same size, another time: the preparation of the download compares the content (6.2).</summary>
    NotCompared,

    /// <summary>Deleted on the server since the baseline: only reported, returned only when the user checks it (9.2).</summary>
    DeletedOnServer,

    /// <summary>Deleted on the PC since the baseline: only reported, returned only when the user checks it (9.2).</summary>
    DeletedOnPc,

    /// <summary>A lock on the server or on the PC: somebody has the file open; the comparison stays in <see cref="FolderFileResult.Comparison"/>.</summary>
    Locked,

    /// <summary>
    /// The file could not be read (access denied, an error of the SHA-256), or a link, a hidden or a system item is in its
    /// way on the other side (<see cref="FolderFileResult.InTheWay"/>).
    /// </summary>
    Error,

    /// <summary>The check on the PC only (4.6): the copy on the PC matches its baseline, the server was not read.</summary>
    NotChecked,

    /// <summary>
    /// Never transferred in any direction (CLAUDE.md, rule 11; <see cref="TransferRules"/>): it does not change the summary
    /// of the folder, neither its content nor its locks are read, and the comparison by the listings stays in
    /// <see cref="FolderFileResult.Comparison"/>.
    /// </summary>
    NotTransferred,
}

/// <summary>Summary of a managed folder in the main window (docs/rozbor_m3b.md, 5.2): the first row of its table that holds.</summary>
public enum ManagedFolderState
{
    /// <summary>Before Check server (F5), no change on the PC since the baselines.</summary>
    NotChecked,

    /// <summary>Before Check server (F5), new, changed or deleted files on the PC.</summary>
    ModifiedNotChecked,

    /// <summary>The working folders do not answer: the NAS in the temporary mode, otherwise a drive.</summary>
    WorkingFoldersUnavailable,

    ServerUnavailable,

    /// <summary>The main folder or the managed folder is missing on the server; StorageFerry never creates it there.</summary>
    ServerFolderMissing,

    /// <summary>A listing failed otherwise than by its time limit.</summary>
    Error,

    Conflict,

    DownloadAndUpload,

    ToDownload,

    ToUpload,

    /// <summary>Only files deleted on one side.</summary>
    Deleted,

    Unchanged,
}

/// <summary>
/// A link, a hidden or a system item that the check of a managed folder skipped, although the other side has a file there:
/// the side (<see cref="FolderPlace.Server"/> or <see cref="FolderPlace.Pc"/>) and the full path of the item.
/// </summary>
public sealed record SkippedItem(FolderPlace Place, string Path);

/// <summary>Result of the check of one file in a managed folder. The details are in the language of the application.</summary>
public sealed class FolderFileResult
{
    /// <summary>Path from the managed folder, e.g. "SKLEP\Nabídka 2026-040.pdf".</summary>
    public required string RelativePath { get; init; }

    /// <summary>The status shown: <see cref="FolderFileState.NotTransferred"/>, <see cref="FolderFileState.Error"/> or <see cref="FolderFileState.Locked"/> before the comparison.</summary>
    public required FolderFileState State { get; init; }

    /// <summary>The comparison of the two sides, also under a lock (the windows choose by it, 6.1 and 7.1).</summary>
    public required FolderFileState Comparison { get; init; }

    /// <summary>The file on the server (size and time from the listing); null when it is not there or the server was not read.</summary>
    public FolderEntry? Server { get; init; }

    /// <summary>The file on the PC (in the temporary mode on the NAS); null when it is not there.</summary>
    public FolderEntry? Pc { get; init; }

    public bool HasBaseline { get; init; }

    /// <summary>The file is the same on both sides, but its baseline is missing or old: the next download or upload saves it (4.5).</summary>
    public bool NeedsBaseline { get; init; }

    /// <summary>A file deleted on one side was saved again on the other side since its baseline (4.4).</summary>
    public bool ChangedOnOtherSide { get; init; }

    public LockInfo? ServerLock { get; init; }

    public LockInfo? PcLock { get; init; }

    /// <summary>
    /// The skipped item in place of the file or of a folder above it on the side where the file was not found, or null.
    /// Nobody knows whether the file lies behind it and nothing is written there (CLAUDE.md, rule 10), so the state is
    /// <see cref="FolderFileState.Error"/> and not new or deleted (docs/rozbor_m4b.md, 3.1).
    /// </summary>
    public SkippedItem? InTheWay { get; init; }

    /// <summary>Sentences for the column Details of the window Folder files.</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>Technical reason of the status Error, for the log; null when the reason is <see cref="InTheWay"/>.</summary>
    public string? ErrorMessage { get; init; }

    public FileStatusKind Kind => KindOf(State);

    /// <summary>Colors of docs/rozbor_m3b.md, 5.1: to download orange, to upload blue, what needs the user red.</summary>
    public static FileStatusKind KindOf(FolderFileState state) => state switch
    {
        FolderFileState.Unchanged => FileStatusKind.Ok,
        FolderFileState.NewOnPc or FolderFileState.ChangedOnPc => FileStatusKind.Info,
        FolderFileState.NewOnServer or FolderFileState.ChangedOnServer or FolderFileState.DeletedOnServer or FolderFileState.DeletedOnPc => FileStatusKind.Warning,
        FolderFileState.NotCompared or FolderFileState.NotChecked or FolderFileState.NotTransferred => FileStatusKind.Neutral,
        _ => FileStatusKind.Error,
    };
}

/// <summary>Result of the check of one managed folder: its summary, the files (sorted by the relative path) and what was skipped.</summary>
public sealed class FolderCheckResult
{
    public required ManagedFolder Folder { get; init; }

    public required ManagedFolderState State { get; init; }

    /// <summary>The files were compared with the server (Check server); false after the check on the PC only or when the server failed.</summary>
    public bool ServerChecked { get; init; }

    /// <summary>
    /// Sentences of the states without a comparison (unavailable, missing on the server, error); empty otherwise, also when
    /// the folder cannot be read because of the link in its place (<see cref="LinkDetail"/>).
    /// </summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>Technical reason of the status Error, for the log; null when the reason is the link in place of the folder.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Full path of the managed folder on the server when a link is in its place (CLAUDE.md, rule 10), otherwise null: the
    /// folder is compared and downloaded, but nothing is uploaded there.
    /// </summary>
    public string? ServerLink { get; init; }

    /// <summary>The same on the PC (in the temporary mode on the NAS): the folder is uploaded, but nothing is downloaded there.</summary>
    public string? PcLink { get; init; }

    /// <summary>The sentences about these links for the details; empty without them.</summary>
    public string LinkDetail =>
        string.Join(" ", new[] { ServerLink, PcLink }.OfType<string>().Select(folder => TextFormat.Format(Strings.Check_FolderIsLink, folder)));

    public IReadOnlyList<FolderFileResult> Files { get; init; } = [];

    /// <summary>Relative paths of the skipped files and folders of both sides (case does not matter).</summary>
    public IReadOnlySet<string> SkippedPaths { get; init; } = NoFolders;

    /// <summary>Full paths of the files and folders of both sides whose name is not valid, for the log (<see cref="FolderTree.InvalidNames"/>).</summary>
    public IReadOnlyList<string> InvalidNames { get; init; } = [];

    /// <summary>Skipped files and folders of both sides, each relative path once (4.3), and those with an invalid name.</summary>
    public int Skipped => SkippedPaths.Count + InvalidNames.Count;

    /// <summary>Full paths of the links that were not followed, for the log.</summary>
    public IReadOnlyList<string> Links { get; init; } = [];

    /// <summary>
    /// Relative paths of the subfolders on the server that were listed (case does not matter): the window of the upload
    /// shows the subfolders the upload creates (docs/rozbor_m3b.md, 7.1). Empty when the server was not read.
    /// </summary>
    public IReadOnlySet<string> ServerFolders { get; init; } = NoFolders;

    /// <summary>Relative paths of the subfolders on the PC (in the temporary mode on the NAS) that were listed (6.1).</summary>
    public IReadOnlySet<string> PcFolders { get; init; } = NoFolders;

    /// <summary>The managed folder is not on the PC (in the temporary mode on the NAS) yet: the first download creates it.</summary>
    public bool PcFolderMissing { get; init; }

    /// <summary>The state <see cref="ManagedFolderState.ServerFolderMissing"/> because the main folder of the group is missing, not the managed folder.</summary>
    public bool MainFolderMissing { get; init; }

    public FileStatusKind Kind => State switch
    {
        ManagedFolderState.NotChecked => FileStatusKind.Neutral,
        ManagedFolderState.ModifiedNotChecked or ManagedFolderState.ToUpload => FileStatusKind.Info,
        ManagedFolderState.ServerFolderMissing or ManagedFolderState.DownloadAndUpload or ManagedFolderState.ToDownload or ManagedFolderState.Deleted => FileStatusKind.Warning,
        ManagedFolderState.Unchanged => FileStatusKind.Ok,
        _ => FileStatusKind.Error,
    };

    /// <summary>Number of the files in one of the states.</summary>
    public int Count(params FolderFileState[] states) => Files.Count(file => states.Contains(file.State));

    /// <summary>Relative paths of the files that are never transferred (CLAUDE.md, rule 11), for the log.</summary>
    public IReadOnlyList<string> NotTransferred => Files.Where(file => file.State == FolderFileState.NotTransferred).Select(file => file.RelativePath).ToList();

    /// <summary>
    /// The files the application knows on both sides – with a baseline and a copy on each side that was read. A mass change
    /// is measured against them; new files and files that are never transferred do not count (docs/rozbor_m4c.md, 3.2).
    /// </summary>
    public int Known => Files.Count(file => file is { HasBaseline: true, Pc: not null, State: not FolderFileState.NotTransferred } && (file.Server is not null || !ServerChecked));

    /// <summary>
    /// So many files changed on the server since their baselines that the download does not check them by itself
    /// (CLAUDE.md, rule 12), or null. A file somebody has open counts too.
    /// </summary>
    public MassChange? MassChangeOnServer => MassChangeOf(FolderFileState.ChangedOnServer);

    /// <summary>The same on the PC (in the temporary mode on the NAS) for the upload.</summary>
    public MassChange? MassChangeOnPc => MassChangeOf(FolderFileState.ChangedOnPc);

    private MassChange? MassChangeOf(FolderFileState changed) =>
        MassChange.Of(Files.Count(file => file.Comparison == changed && file.State != FolderFileState.NotTransferred), Known);

    /// <summary>
    /// The baselines of files that are on neither side: they are forgotten after a download or an upload (4.1). Not of a
    /// file with a skipped item in its way: it may lie behind it, and without its baseline a file deleted on the PC would
    /// come back as new, not only when the user asks for it (CLAUDE.md, rule 3).
    /// </summary>
    public IReadOnlyList<string> GoneFrom(IEnumerable<string> baselines)
    {
        ArgumentNullException.ThrowIfNull(baselines);

        var present = FolderSet(Files.Select(file => file.RelativePath));
        return baselines.Where(path => !present.Contains(path) && !MayLieBehindSkipped(path)).ToList();
    }

    private bool MayLieBehindSkipped(string relativePath)
    {
        for (var path = relativePath; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
        {
            if (SkippedPaths.Contains(path))
                return true;
        }

        return false;
    }

    private static readonly IReadOnlySet<string> NoFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The subfolders of a tree as a set without case.</summary>
    public static IReadOnlySet<string> FolderSet(IEnumerable<string> relativeFolders) => new HashSet<string>(relativeFolders, StringComparer.OrdinalIgnoreCase);
}
