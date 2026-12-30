// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The only writes to the NAS as the mirror of the PC (CLAUDE.md, rules 5 and 10; docs/rozbor_m4.md, 5 and 6); only
/// <see cref="NasSyncService"/> creates it – a test of the source code checks that. It writes only into the root folder of
/// one group on the NAS and under it, never through a link there: missing folders, copies over a temporary file next to the
/// target (checked by SHA-256 and renamed), and backups, which are only added – after the yearly move from Backup to
/// Archive. Nothing is deleted but its own temporary files.
/// </summary>
internal sealed class NasWriter : RootedWriter
{
    private readonly string _archiveFolder;
    private readonly int _newestBackupYear;
    private readonly List<string> _managedFolders;
    private readonly HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase);
    private int? _newestYear;

    /// <param name="group">The group; every write lies in its root folder on the NAS or under it.</param>
    /// <param name="newestBackupYear">The newest year of the backups this synchronization adds, so that the yearly move runs once.</param>
    /// <param name="log">Created folders and moved items go there.</param>
    /// <param name="settings">Limits of the writes.</param>
    public NasWriter(NasGroup group, int newestBackupYear, AppLog log, WriteSettings settings)
        : base(RootOf(group), log, settings)
    {
        BackupFolder = group.FolderOf(FolderPlace.Nas, FolderKind.Backup);
        _archiveFolder = group.FolderOf(FolderPlace.Nas, FolderKind.Archive);
        _newestBackupYear = newestBackupYear;
        _managedFolders = group.Group.ManagedFolders.Select(folder => group.ManagedFolder(FolderPlace.Nas, folder)).OfType<string>().Select(PathRules.Normalize).ToList();
    }

    /// <summary>The folder Backup of the group on the NAS.</summary>
    public string BackupFolder { get; }

    /// <summary>
    /// Saves the file to Backup on the NAS under the given name – a copy on the NAS that something else changed, before it
    /// is overwritten (5.3), or a backup from the PC that is missing (5.4). The yearly move comes first, once per
    /// synchronization; a backup of an older year goes straight to Archive\yyyy; the same content is not copied again,
    /// another one with the same name gets " (2)" …
    /// </summary>
    public async Task<BackupTargetResult> BackupAsync(string source, string backupName, int year, DateTime lastWriteUtc, CancellationToken cancellationToken)
    {
        if (_newestYear is null)
        {
            // The move would go through a link too: out of Backup, into Archive or into a year there.
            await EnsureNoLinkAsync(BackupFolder, cancellationToken).ConfigureAwait(false);
            await EnsureNoLinkAsync(_archiveFolder, cancellationToken).ConfigureAwait(false);
            var archive = YearlyArchive.Prepare(BackupFolder, _archiveFolder, Math.Max(year, _newestBackupYear), checkYearFolder: Links.EnsureNoLink);
            LogYearlyMove(archive);
            _newestYear = archive.NewestYear;
        }

        var folder = year < _newestYear ? Path.Combine(_archiveFolder, year.ToString("0000", CultureInfo.InvariantCulture)) : BackupFolder;
        await EnsureFolderAsync(folder, cancellationToken).ConfigureAwait(false);
        var hash = await FileWriting.HashAsync(source, Settings.NoProgress, cancellationToken).ConfigureAwait(false);
        var length = await FileOps.WithTimeoutAsync(() => new FileInfo(source).Length, Settings.ReadTimeout, cancellationToken).ConfigureAwait(false);
        var target = await BackupTarget.ResolveAsync(folder, backupName, length, hash, new BackupReadLimits(Settings.ReadTimeout, Settings.NoProgress), cancellationToken).ConfigureAwait(false);
        if (!target.AlreadyThere)
            await WriteViaTempAsync(source, target.Path, lastWriteUtc, hash, overwrite: false, cancellationToken).ConfigureAwait(false);
        return target;
    }

    /// <summary>
    /// Creates the folder and the missing folders above it up to the root folder of the group, each alone from the top, and
    /// reports each one as soon as it is there. The root folder is created only when the folder above it exists – Windows
    /// refuses it otherwise and nothing is created (CLAUDE.md, rule 5). Every write goes through here first, so the whole
    /// way from the root folder is looked at: a link on it ends with <see cref="LinkedFolderException"/>.
    /// </summary>
    public override async Task CreateFoldersAsync(string folder, Action<string> created, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(created);
        Guard(folder);
        EnsureFolderTransferred(folder);
        foreach (var path in Links.WayTo(folder).Prepend(Root))
        {
            if (await ExistsAsync(path, cancellationToken).ConfigureAwait(false))
                continue;

            Settings.Checkpoint?.Invoke(OperationPoint.FolderCreate, path);
            if (FileWriting.CreateSingleFolder(path))
            {
                _existing.Add(path);
                created(path);
            }
            else
            {
                // Somebody else made it meanwhile, maybe as a link.
                await ExistsAsync(path, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Each folder is looked at once per synchronization (CLAUDE.md, rule 10): there may be thousands of files.</summary>
    public override async Task EnsureNoLinkAsync(string folder, CancellationToken cancellationToken)
    {
        foreach (var path in Links.WayTo(folder))
        {
            if (!await ExistsAsync(path, cancellationToken).ConfigureAwait(false))
                return;
        }
    }

    protected override string? ManagedFolderOf(string path)
    {
        var normalized = PathRules.Normalize(path);
        return _managedFolders.Find(folder => PathRules.IsSameOrInside(folder, normalized));
    }

    /// <summary>The folder is there and is no link; what was found is remembered for the rest of the synchronization.</summary>
    private async Task<bool> ExistsAsync(string folder, CancellationToken cancellationToken)
    {
        if (_existing.Contains(folder))
            return true;
        if (!await Links.ExistsAsync(folder, cancellationToken).ConfigureAwait(false))
            return false;

        _existing.Add(folder);
        return true;
    }

    private static string RootOf(NasGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return group.HasValidPaths ? group.NasRoot : throw new ArgumentException("The folders of the group cannot be derived.", nameof(group));
    }
}
