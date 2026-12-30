// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>Place of a root that did not answer in a round of reads.</summary>
public enum RootPlace
{
    Server,
    WorkingFolders,

    /// <summary>The NAS as the mirror of the PC (M4); only the synchronization to the NAS reads it.</summary>
    Nas,
}

/// <summary>A root (\\server\share\ or a disk) that did not answer – at once, or during a read (VPN or NAS gone meanwhile).</summary>
public sealed record UnavailableRoot(string Root, RootPlace Place, bool StoppedAnswering);

/// <summary>Unmanaged files of one folder (Current or Working) of a group, for the log (docs/rozbor_m2.md, 8).</summary>
public sealed record UnmanagedFolder(string Group, string FolderName, string Folder, IReadOnlyList<string> Files);

/// <summary>A folder in whose place is a link, for the log: the name of its group or of the managed folder and its full path.</summary>
public sealed record FolderLink(string Name, string Path);

/// <summary>Temporary files of the application left in one folder by an interrupted operation (docs/rozbor_m3.md, 6.2 C).</summary>
public sealed record LeftoverFolder(string Folder, IReadOnlyList<string> Files);

/// <summary>
/// Result of one round of the check: the files and the managed folders in the order of the items, the roots that did not
/// answer, the unmanaged files.
/// </summary>
public sealed record CheckRoundResult
{
    public required IReadOnlyList<FileCheckResult> Results { get; init; }

    /// <summary>The managed folders in the order of their items (docs/rozbor_m3b.md, 5); empty in the rounds of files only.</summary>
    public IReadOnlyList<FolderCheckResult> Folders { get; init; } = [];

    public required IReadOnlyList<UnavailableRoot> UnavailableRoots { get; init; }

    public required IReadOnlyList<UnmanagedFolder> Unmanaged { get; init; }

    /// <summary>The links in place of the folders of the groups and of the managed folders, each once (docs/rozbor_m4b.md, 3.3).</summary>
    public IReadOnlyList<FolderLink> FolderLinks { get; init; } = [];

    /// <summary>Old temporary files of the application in the listed folders (Current, Working, the main folder on the server).</summary>
    public IReadOnlyList<LeftoverFolder> LeftoverTemps { get; init; } = [];

    /// <summary>The same round with the roots that stopped answering after it; a root the round already has stays once.</summary>
    public CheckRoundResult WithUnavailable(IEnumerable<UnavailableRoot> roots) => this with
    {
        UnavailableRoots = UnavailableRoots.Concat(roots).DistinctBy(root => (root.Root.ToUpperInvariant(), root.Place)).ToList(),
    };
}

/// <summary>
/// Work with the company server (reference: ServerSyncService). The check (ServerSyncService.Check.cs) only reads and
/// writes nowhere (docs/rozbor_m2.md, 10); the download (ServerSyncService.Download.cs) writes only into the working
/// folders; the upload (ServerSyncService.Upload.cs) is the only code that writes to the server (CLAUDE.md, rule 1).
/// </summary>
public sealed partial class ServerSyncService
{
    /// <summary>One read of a file on the network may take at most this long (docs/rozbor_m2.md, 4.2).</summary>
    public static readonly TimeSpan DefaultReadTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Contents of the lock files the check read while the application runs, by the size and time of each lock
    /// (docs/rozbor_m3.md, 22.4, variant A): the check reads a lock only when it is new or changed, the check right before
    /// a write never – it takes who has the document open from here.
    /// </summary>
    private readonly ReadMemory<byte[]> _lockContents = new();

    /// <summary>The Subject of the documents the check read, by the size and time of each document (22.4).</summary>
    private readonly ReadMemory<string?> _subjects = new();

    /// <summary>How long a root or a folder may take to answer (CLAUDE.md, rule 6).</summary>
    public TimeSpan ProbeTimeout { get; init; } = ReachabilityCache.DefaultTimeout;

    /// <summary>How long one read may take: the listing of a folder, the facts of a file, a lock, the Subject, the hash.</summary>
    public TimeSpan ReadTimeout { get; init; } = DefaultReadTimeout;

    /// <summary>Everything the check reads; the tests give one that hangs or counts.</summary>
    public ICheckReader Reader { get; init; } = new FileSystemCheckReader();

    /// <summary>Whether LibreOffice runs on this computer (a lock left behind by a crash).</summary>
    public IProcessList Processes { get; init; } = new SystemProcessList();

    /// <summary>The clock for the age of a lock.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>A new round of checks of roots and folders; the tests give one with paths that hang.</summary>
    internal Func<TimeSpan, ReachabilityCache> NewRound { get; init; } = timeout => new ReachabilityCache(timeout);

    /// <summary>Reads right before a write: facts through an open handle, locks by name (docs/rozbor_m3.md, 5.2).</summary>
    public IFreshReader FreshReader { get; init; } = new FileSystemFreshReader();

    /// <summary>A copy that transfers no block for this long is stopped (docs/rozbor_m3.md, 11).</summary>
    public TimeSpan NoProgressTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The check right before the write to the server comes at least this long after the listing of the main folder in
    /// the preparation: the listing and "not found" in the cache of the SMB client are then expired (5.1 and 5.2).
    /// </summary>
    public TimeSpan FinalCheckGap { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Attempts of a rename onto a target held open by another program, and the pause between them (5.3).</summary>
    public int RenameAttempts { get; init; } = 3;

    public TimeSpan RenamePause { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Folder of the temporary files on this computer (%TEMP%\StorageFerry); the tests give a folder of the workspace.</summary>
    public string LocalTempFolder { get; init; } = TempFiles.DefaultLocalFolder;

    /// <summary>The tests step in at the points of the download and the upload (an error, a colleague); null in the application.</summary>
    internal Action<OperationPoint, string>? Checkpoint { get; init; }

    /// <summary>Whole seconds of a limit for the texts ("does not answer within 5 s").</summary>
    public static int Seconds(TimeSpan limit) => Math.Max(1, (int)Math.Ceiling(limit.TotalSeconds));
}
