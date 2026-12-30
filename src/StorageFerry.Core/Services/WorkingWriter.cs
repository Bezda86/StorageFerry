// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// Writes of the download and the upload into the working folders of one group – on the PC, in the temporary mode on the
/// NAS (docs/rozbor_m3.md, 3, 4.1 and 7.1): backups with the yearly move, copies over a temporary file with the check of
/// the SHA-256 and the rename, and the folders that are missing; the files of the managed folders the same way without
/// backups (docs/rozbor_m3b.md, 6.3). Every target lies under the root folder of the group – a file of a managed folder
/// under that folder (<see cref="RootedWriter"/>) – and is not written through a link: the whole way to it is looked at
/// anew before each write, also before each item of the yearly move (CLAUDE.md, rule 10). Each created folder, moved item
/// and leftover temporary file goes to the log; the backups are logged by the operation, which knows what they are.
/// </summary>
internal sealed class WorkingWriter : RootedWriter
{
    private readonly CheckItem? _item;

    public WorkingWriter(CheckItem item, AppLog log, WriteSettings settings)
        : base(RootOf(item), log, settings)
    {
        _item = item;
    }

    /// <summary>
    /// The writer of the files of a managed folder (docs/rozbor_m3b.md, 6.3): it writes only under that folder, never next
    /// to it into Working or Current (docs/bezpecnost.md, finding 6), and without backups – these files have none. The
    /// missing folders are created from the root folder of the group.
    /// </summary>
    public WorkingWriter(FolderCheckItem item, AppLog log, WriteSettings settings)
        : base(RootOf(item), log, settings, item.PcFolder)
    {
    }

    /// <summary>
    /// Saves the file to the folder Backup under the given name (docs/rozbor_m3.md, 7.1): first the yearly move, then the
    /// name in Backup (or in Archive\yyyy for an older year), the same content is not copied again, another one gets
    /// " (2)" … The copy goes over a temporary file in the folder and is renamed without an overwrite. With a link in place
    /// of Backup or Archive nothing is moved or saved: the yearly move would take foreign files away from where it leads.
    /// </summary>
    public async Task<BackupTargetResult> BackupAsync(string source, string backupName, DateTime lastWriteUtc, CancellationToken cancellationToken)
    {
        if (_item is null)
            throw new InvalidOperationException("The files of a managed folder have no backups.");

        var backupFolder = _item.BackupFolder!;
        var archiveFolder = _item.ArchiveFolder!;
        await EnsureNoLinkAsync(backupFolder, cancellationToken).ConfigureAwait(false);
        await EnsureNoLinkAsync(archiveFolder, cancellationToken).ConfigureAwait(false);
        var year = TimeZoneInfo.ConvertTimeFromUtc(AsUtc(lastWriteUtc), TimeZoneInfo.Local).Year;
        var archive = YearlyArchive.Prepare(backupFolder, archiveFolder, year, checkYearFolder: yearFolder =>
        {
            Links.EnsureNoLink(backupFolder);
            Links.EnsureNoLink(yearFolder);
        });
        LogYearlyMove(archive);
        if (archive.LeftoverTemps.Count > 0)
            Log.Warning(TextFormat.Format(Strings.Log_TempLeftover, backupFolder, string.Join(", ", archive.LeftoverTemps), Strings.App_Name));

        await EnsureFolderAsync(archive.TargetFolder, cancellationToken).ConfigureAwait(false);
        var hash = await FileWriting.HashAsync(source, Settings.NoProgress, cancellationToken).ConfigureAwait(false);
        var length = new FileInfo(source).Length;
        var target = await BackupTarget.ResolveAsync(archive.TargetFolder, backupName, length, hash, cancellationToken).ConfigureAwait(false);
        if (!target.AlreadyThere)
            await WriteViaTempAsync(source, target.Path, lastWriteUtc, hash, overwrite: false, cancellationToken).ConfigureAwait(false);
        return target;
    }

    /// <summary>
    /// Replaces the copy in Current or Working with the source: a temporary file next to it with the given time, the
    /// SHA-256 read back, the rename with the overwrite (whole or not at all).
    /// </summary>
    public async Task ReplaceAsync(string source, string target, DateTime lastWriteUtc, string expectedHash, CancellationToken cancellationToken)
    {
        await EnsureFolderAsync(Path.GetDirectoryName(target)!, cancellationToken).ConfigureAwait(false);
        await WriteViaTempAsync(source, target, lastWriteUtc, expectedHash, overwrite: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Looked at anew every time: a folder may have been replaced by a link since the last write.</summary>
    public override Task EnsureNoLinkAsync(string folder, CancellationToken cancellationToken) => Links.EnsureNoLinkAsync(folder, cancellationToken);

    /// <summary>
    /// Creates the folder and the missing folders above it up to the root folder of the group, from the top – the root
    /// folder too, with the folders above it. Before each one the way to it is looked at (it may be missing only because a
    /// link above it leads nowhere) and at the end the whole way, so the folder is there and not behind a link.
    /// </summary>
    public override async Task CreateFoldersAsync(string folder, Action<string> created, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(created);
        Guard(folder);
        EnsureFolderTransferred(folder);
        var missing = new Stack<string>();
        for (var path = PathRules.Normalize(folder); !Directory.Exists(path); path = Path.GetDirectoryName(path)!)
        {
            missing.Push(path);
            if (string.Equals(path, Root, StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(path) is null)
                break;
        }

        while (missing.TryPop(out var path))
        {
            Settings.Checkpoint?.Invoke(OperationPoint.FolderCreate, path);
            await EnsureNoLinkAsync(path, cancellationToken).ConfigureAwait(false);
            Directory.CreateDirectory(path);
            created(path);
        }

        await EnsureNoLinkAsync(folder, cancellationToken).ConfigureAwait(false);
    }

    private static string RootOf(CheckItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.HasValidPaths ? item.WorkingRoot! : throw new ArgumentException("The folders of the group cannot be derived.", nameof(item));
    }

    private static string RootOf(FolderCheckItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.HasValidPaths ? item.WorkingRoot! : throw new ArgumentException("The folders of the group cannot be derived.", nameof(item));
    }

    private static DateTime AsUtc(DateTime time) => time.Kind switch
    {
        DateTimeKind.Local => time.ToUniversalTime(),
        DateTimeKind.Unspecified => DateTime.SpecifyKind(time, DateTimeKind.Utc),
        _ => time,
    };
}
