// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>
/// One active file for the check (docs/rozbor_m2.md, 2.1): its group, the folder names and the paths derived from them –
/// the file on the server, the working copy in Working and the copy in Current. In the temporary mode the working
/// folders lie on the NAS; the paths are derived the same way.
/// </summary>
public sealed class CheckItem
{
    public CheckItem(FolderGroup group, TrackedFile file, FolderNames names, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(names);

        Group = group;
        File = file;
        Names = names;
        WorkingFoldersOnNas = workingFoldersOnNas;

        var folders = GroupFolders.For(group, names);
        ServerFolder = folders.PathOf(FolderPlace.Server, FolderKind.ServerMain);
        ServerBackupFolder = folders.PathOf(FolderPlace.Server, FolderKind.ServerBackup);
        WorkingRoot = folders.PathOf(FolderPlace.Pc, FolderKind.Root);
        WorkingFolder = folders.PathOf(FolderPlace.Pc, FolderKind.Working);
        CurrentFolder = folders.PathOf(FolderPlace.Pc, FolderKind.Current);
        BackupFolder = folders.PathOf(FolderPlace.Pc, FolderKind.Backup);
        ArchiveFolder = folders.PathOf(FolderPlace.Pc, FolderKind.Archive);
        if (PathRules.IsValidName(file.FileName))
        {
            ServerFile = folders.ServerFile(file.FileName);
            WorkingFile = folders.PcWorkingFile(file.FileName);
            CurrentFile = folders.FilePath(FolderPlace.Pc, FolderKind.Current, file.FileName);
        }
    }

    public FolderGroup Group { get; }

    public TrackedFile File { get; }

    public FolderNames Names { get; }

    /// <summary>Temporary mode: the working folders (place PC) lie on the NAS (texts with NAS, NAS unavailable).</summary>
    public bool WorkingFoldersOnNas { get; }

    public string GroupName => AppSettings.NameOf(Group);

    public string FileName => File.FileName.Trim();

    /// <summary>Main folder of the group on the server.</summary>
    public string? ServerFolder { get; }

    public string? ServerFile { get; }

    /// <summary>Folder Backup on the server (docs/rozbor_m3.md, 7.2): the upload creates it when it is missing.</summary>
    public string? ServerBackupFolder { get; }

    /// <summary>Folders Backup and Archive of the working folders (docs/rozbor_m3.md, 7.1).</summary>
    public string? BackupFolder { get; }

    public string? ArchiveFolder { get; }

    /// <summary>Root folder of the working folders (the root folder on the PC, in the temporary mode on the NAS).</summary>
    public string? WorkingRoot { get; }

    public string? WorkingFolder { get; }

    public string? WorkingFile { get; }

    public string? CurrentFolder { get; }

    public string? CurrentFile { get; }

    /// <summary>All paths could be derived; otherwise the settings were edited by hand and the file gets the status Error.</summary>
    public bool HasValidPaths =>
        ServerFolder is not null && ServerFile is not null && ServerBackupFolder is not null && WorkingRoot is not null
        && WorkingFolder is not null && WorkingFile is not null && CurrentFolder is not null && CurrentFile is not null
        && BackupFolder is not null && ArchiveFolder is not null;

    /// <summary>The active files of the settings: the groups in their order, in each group its files.</summary>
    public static IReadOnlyList<CheckItem> ActiveFiles(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var names = settings.EffectiveFolderNames;
        return settings.Groups
            .SelectMany(group => group.Files.Where(file => file.IsActive).Select(file => new CheckItem(group, file, names, settings.WorkingFoldersOnNas)))
            .ToList();
    }
}
