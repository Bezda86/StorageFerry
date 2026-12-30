// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Localization;

namespace StorageFerry.Core.Models;

/// <summary>Color of a status (design/vzhled.md): gray, green, blue, orange, red.</summary>
public enum FileStatusKind
{
    Neutral,
    Ok,
    Info,
    Warning,
    Error,
}

/// <summary>
/// Status of a managed file after the check (reference: FileState; docs/rozbor_m2.md, 3). "PC" in the names means the
/// working folders, which lie on the NAS in the temporary mode – the texts follow the place, the names stay.
/// </summary>
public enum FileState
{
    /// <summary>The server was not checked – only the working copy is known (after the start).</summary>
    NotChecked,

    /// <summary>No baseline: the file was never downloaded by the application.</summary>
    NotDownloaded,

    Ok,

    /// <summary>The working copy was modified, the server not – ready to upload.</summary>
    ModifiedOnPc,

    /// <summary>No baseline, no file on the server, but a working copy: the upload creates the file.</summary>
    NewOnPc,

    ChangedOnServer,

    /// <summary>Both the server and the working copy differ from the baseline.</summary>
    Conflict,

    /// <summary>The file on the server has a lock: somebody has it open.</summary>
    Locked,

    ServerUnavailable,

    /// <summary>The working folders do not answer: the NAS in the temporary mode, otherwise a disconnected drive (new in M2).</summary>
    WorkingFoldersUnavailable,

    /// <summary>The file or the main folder is missing on the server.</summary>
    ServerFileMissing,

    /// <summary>There is a baseline, but the working copy is missing.</summary>
    PcFileMissing,

    Error,
}

/// <summary>A folder of a group in whose place is a link: it is read through, but nothing is written there (CLAUDE.md, rule 10).</summary>
public sealed record LinkedFolder(FolderKind Kind, string Path);

/// <summary>Result of the check of one file (reference: FileCheckResult). The details are in the language of the application.</summary>
public sealed class FileCheckResult
{
    public required TrackedFile File { get; init; }

    public required FileState State { get; init; }

    /// <summary>
    /// Sentences about the status for the column Details; empty when Working cannot be read because of the link in its place
    /// (<see cref="LinkDetail"/>).
    /// </summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>Technical reason of the status Error, for the log; null when the reason is the link in place of Working.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// The folders of the group in whose place is a link: Backup on the server (only after Check server), then Current,
    /// Working, Backup and Archive in the working folders. A year in Archive is not looked at (docs/rozbor_m4b.md, 3.1).
    /// </summary>
    public IReadOnlyList<LinkedFolder> LinkedFolders { get; init; } = [];

    /// <summary>
    /// The sentences about all these links for the column Details; empty without them. The windows name only those an
    /// operation would write through.
    /// </summary>
    public string LinkDetail =>
        string.Join(" ", LinkedFolders.Select(link => TextFormat.Format(Strings.Check_FolderIsLink, link.Path)));

    /// <summary>The file on the server was read (its version is known).</summary>
    public bool ServerChecked { get; init; }

    /// <summary>The working copy could be read (its version is known).</summary>
    public bool WorkingChecked { get; init; }

    /// <summary>The working copy is there (when the working folders answered).</summary>
    public bool WorkingExists { get; init; }

    /// <summary>The working copy differs from the baseline; null when it cannot be told (no baseline, no copy).</summary>
    public bool? PcModified { get; init; }

    /// <summary>The file on the server differs from the baseline in its time or size; null when it cannot be told.</summary>
    public bool? ServerModified { get; init; }

    public LockInfo? ServerLock { get; init; }

    public LockInfo? WorkingLock { get; init; }

    public LockInfo? CurrentLock { get; init; }

    /// <summary>The copy in the folder Current differs from the baseline (it is not meant to be edited).</summary>
    public bool CurrentModified { get; init; }

    public DateTime? ServerLastWriteUtc { get; init; }

    /// <summary>Version from the properties of the document (Subject) – the working copy.</summary>
    public string? PcVersion { get; init; }

    /// <summary>Version from the properties of the document (Subject) – the file on the server.</summary>
    public string? ServerVersion { get; init; }

    public FileStatusKind Kind => State switch
    {
        FileState.NotChecked => PcModified == true ? FileStatusKind.Info : FileStatusKind.Neutral,
        FileState.NotDownloaded => FileStatusKind.Neutral,
        FileState.Ok => FileStatusKind.Ok,
        FileState.ModifiedOnPc => FileStatusKind.Info,
        FileState.NewOnPc => FileStatusKind.Info,
        FileState.ChangedOnServer => FileStatusKind.Warning,
        FileState.ServerFileMissing => FileStatusKind.Warning,
        FileState.PcFileMissing => FileStatusKind.Warning,
        _ => FileStatusKind.Error,
    };
}
