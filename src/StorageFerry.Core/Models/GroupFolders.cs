// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Models;

/// <summary>Where a folder of a group lies.</summary>
public enum FolderPlace
{
    Server,
    Pc,
    Nas,
}

/// <summary>Folders of a group (docs/slozky.md).</summary>
public enum FolderKind
{
    /// <summary>Main folder on the server – the root folder of the group there; the managed files lie in it.</summary>
    ServerMain,

    /// <summary>Backup on the server: previous versions before each upload; it only grows.</summary>
    ServerBackup,

    /// <summary>Root folder of the group on the PC or on the NAS.</summary>
    Root,

    /// <summary>Current on the PC and the NAS: copy of the latest version from the server.</summary>
    Current,

    /// <summary>Working on the PC and the NAS: the copy the user edits.</summary>
    Working,

    /// <summary>Backup on the PC and the NAS: backups of the files of the newest year (not the block Local backups, M6).</summary>
    Backup,

    /// <summary>Archive on the PC and the NAS: older years in subfolders Archive\yyyy.</summary>
    Archive,
}

/// <summary>One folder of a group with its full path; null when the root folder is not a full path or the name is not valid.</summary>
public sealed record GroupFolder(FolderPlace Place, FolderKind Kind, string? Path);

/// <summary>
/// All folders of a group derived from its root folders and the folder names (docs/rozbor_m1b.md, 2.2). Only text:
/// nothing is checked on the disk or the network and nothing is created. Used by the overview in Settings, the tooltip
/// in the main window and later by the check, the download, the upload and the NAS (M2–M4).
/// </summary>
public sealed class GroupFolders
{
    private static readonly FolderKind[] SubfoldersOnPcAndNas = [FolderKind.Current, FolderKind.Working, FolderKind.Backup, FolderKind.Archive];

    private GroupFolders(bool hasNas, IReadOnlyList<GroupFolder> all)
    {
        HasNas = hasNas;
        All = all;
    }

    /// <summary>The group has a root folder on the NAS (otherwise the NAS is skipped for it).</summary>
    public bool HasNas { get; }

    /// <summary>
    /// All folders in the order of the overview: server main folder and Backup; PC root folder, Current, Working, Backup
    /// and Archive; the same on the NAS.
    /// </summary>
    public IReadOnlyList<GroupFolder> All { get; }

    public static GroupFolders For(FolderGroup group, FolderNames names)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(names);

        var serverMain = Root(group.ServerRoot);
        var pcRoot = Root(group.PcRoot);
        var nasRoot = Root(group.NasRoot);

        var all = new List<GroupFolder>
        {
            new(FolderPlace.Server, FolderKind.ServerMain, serverMain),
            new(FolderPlace.Server, FolderKind.ServerBackup, Combine(serverMain, names.ServerBackup)),
            new(FolderPlace.Pc, FolderKind.Root, pcRoot),
        };
        all.AddRange(SubfoldersOnPcAndNas.Select(kind => new GroupFolder(FolderPlace.Pc, kind, Combine(pcRoot, names.NameOf(kind)))));
        all.Add(new GroupFolder(FolderPlace.Nas, FolderKind.Root, nasRoot));
        all.AddRange(SubfoldersOnPcAndNas.Select(kind => new GroupFolder(FolderPlace.Nas, kind, Combine(nasRoot, names.NameOf(kind)))));

        return new GroupFolders(group.HasNasRoot, all);
    }

    /// <summary>Full path of the folder, or null when it cannot be derived.</summary>
    public string? PathOf(FolderPlace place, FolderKind kind) =>
        All.FirstOrDefault(folder => folder.Place == place && folder.Kind == kind)?.Path;

    /// <summary>Full path of the file in the folder, or null when the folder or the file name is not valid.</summary>
    public string? FilePath(FolderPlace place, FolderKind kind, string fileName) =>
        Combine(PathOf(place, kind), fileName);

    /// <summary>The file on the server: directly in the main folder.</summary>
    public string? ServerFile(string fileName) => FilePath(FolderPlace.Server, FolderKind.ServerMain, fileName);

    /// <summary>The copy the user edits: Working on the PC.</summary>
    public string? PcWorkingFile(string fileName) => FilePath(FolderPlace.Pc, FolderKind.Working, fileName);

    /// <summary>
    /// Full path of a managed folder (docs/rozbor_m3b.md, 2): on the server directly in the main folder, on the PC and the
    /// NAS directly in the root folder of the group. Null when the root folder or the name is not valid.
    /// </summary>
    public string? ManagedFolderPath(FolderPlace place, string name) => place switch
    {
        FolderPlace.Server => Combine(PathOf(FolderPlace.Server, FolderKind.ServerMain), name),
        FolderPlace.Pc => Combine(PathOf(FolderPlace.Pc, FolderKind.Root), name),
        _ => Combine(PathOf(FolderPlace.Nas, FolderKind.Root), name),
    };

    private static string? Root(string root) => PathRules.IsFullPath(root) ? PathRules.Normalize(root) : null;

    private static string? Combine(string? folder, string name) =>
        folder is null || !PathRules.IsValidName(name) ? null : Path.Combine(folder, name.Trim());
}
