// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Services;

/// <summary>Where a backup goes: the path of the file, or the path of a backup with the same content that is already there.</summary>
/// <param name="Path">Full path of the backup in the folder.</param>
/// <param name="AlreadyThere">True when a file with the same size and SHA-256 already has this path – no new copy is made.</param>
public sealed record BackupTargetResult(string Path, bool AlreadyThere);

/// <summary>Limits of the reads in a folder of backups on the NAS (CLAUDE.md, rule 6): one look at a name, and no progress of a SHA-256.</summary>
internal sealed record BackupReadLimits(TimeSpan Read, TimeSpan NoProgress);

/// <summary>
/// Chooses the name of a new backup in a folder (docs/slozky.md): the same content is never stored twice, another content
/// with the same name gets " (2)", " (3)" … Nothing is created, copied or overwritten here.
/// </summary>
public static class BackupTarget
{
    /// <summary>A name taken by a folder or by a file whose size cannot be read: never the same backup.</summary>
    private const long NotAFile = -1;

    /// <summary>
    /// Tries the name, then "name (2)", "name (3)" … A candidate with the same size and SHA-256 as the file being backed up
    /// means the backup is already there; the first free name is the target. Candidates that are folders or cannot be
    /// read are skipped. The folder does not have to exist. Candidates are read with shared access (CLAUDE.md, rule 4).
    /// </summary>
    /// <param name="folder">Folder of the backups (Backup, or Archive\yyyy for a backup of an older year).</param>
    /// <param name="backupName">Name from <see cref="BackupName.For"/>.</param>
    /// <param name="length">Size of the file being backed up.</param>
    /// <param name="sha256">SHA-256 of the file being backed up (<see cref="FileOps.ComputeHashAsync(string, CancellationToken)"/>).</param>
    public static Task<BackupTargetResult> ResolveAsync(string folder, string backupName, long length, string sha256, CancellationToken cancellationToken = default) =>
        ResolveAsync(folder, backupName, length, sha256, limits: null, cancellationToken);

    /// <summary>
    /// The same with limits of the reads for the folders on the NAS (M4): a name or a content that does not answer ends
    /// with an exception instead of the next number.
    /// </summary>
    internal static async Task<BackupTargetResult> ResolveAsync(string folder, string backupName, long length, string sha256, BackupReadLimits? limits, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupName);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);

        for (var number = 1; ; number++)
        {
            var name = number == 1 ? backupName : BackupName.WithNumber(backupName, number);
            var path = Path.Combine(folder, name);

            var taken = limits is null ? LengthAt(path) : await FileOps.WithTimeoutAsync(() => LengthAt(path), limits.Read, cancellationToken).ConfigureAwait(false);
            if (taken is null)
                return new BackupTargetResult(path, AlreadyThere: false);
            if (taken == length && await HasContentAsync(path, sha256, limits, cancellationToken).ConfigureAwait(false))
                return new BackupTargetResult(path, AlreadyThere: true);
        }
    }

    /// <summary>The size of the file of the name, <see cref="NotAFile"/> for a folder, null when the name is free.</summary>
    private static long? LengthAt(string path)
    {
        if (Directory.Exists(path))
            return NotAFile;
        if (!File.Exists(path))
            return null;

        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return NotAFile;
        }
    }

    private static async Task<bool> HasContentAsync(string path, string sha256, BackupReadLimits? limits, CancellationToken cancellationToken)
    {
        try
        {
            var hash = limits is null
                ? await FileOps.ComputeHashAsync(path, cancellationToken).ConfigureAwait(false)
                : await FileOps.ComputeHashAsync(path, limits.NoProgress, cancellationToken).ConfigureAwait(false);
            return string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is (IOException and not NoProgressException) or UnauthorizedAccessException)
        {
            // A candidate that cannot be read is not overwritten and not taken as the same backup: the next number follows.
            return false;
        }
    }
}
