// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.Json.Serialization;

namespace StorageFerry.Core.Models;

/// <summary>
/// Folder group (docs/slozky.md): managed files that share the same folders, e.g. UKÁZKA 1. The group has its root folders
/// on the server (the main folder, where the files lie), on the PC and optionally on the NAS; the subfolders follow
/// from them and from the folder names (<see cref="GroupFolders"/>).
/// </summary>
public sealed class FolderGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    /// <summary>Main folder on the company server (UNC or a mapped drive); the managed files lie directly in it.</summary>
    public string ServerRoot { get; set; } = string.Empty;

    /// <summary>
    /// Root folder of the working folders: on a disk of this PC, never on the network (AppSettings.Validate); in the
    /// temporary mode (AppSettings.WorkingFoldersOnNas) on the NAS, but not on the server of a main folder.
    /// </summary>
    public string PcRoot { get; set; } = string.Empty;

    /// <summary>
    /// Root folder on the NAS as a mirror of the PC. Optional – empty means the NAS is skipped for this group; in the
    /// temporary mode it stays empty.
    /// </summary>
    public string NasRoot { get; set; } = string.Empty;

    /// <summary>Managed files of the group in the order of the lists.</summary>
    public List<TrackedFile> Files { get; set; } = [];

    /// <summary>
    /// Managed folders of the group (M3b): folders directly in the main folder on the server, transferred whole without
    /// backups. Missing in settings.json of version 2 = none.
    /// </summary>
    public List<ManagedFolder> ManagedFolders { get; set; } = [];

    [JsonIgnore]
    public bool HasNasRoot => !string.IsNullOrWhiteSpace(NasRoot);

    public FolderGroup Clone()
    {
        var copy = (FolderGroup)MemberwiseClone();
        copy.Files = Files.Select(f => f.Clone()).ToList();
        copy.ManagedFolders = ManagedFolders.Select(f => f.Clone()).ToList();
        return copy;
    }

    /// <summary>Makes a group read from a hand-edited settings.json safe to use: no null texts, lists or files.</summary>
    internal void Normalize()
    {
        Name ??= string.Empty;
        ServerRoot ??= string.Empty;
        PcRoot ??= string.Empty;
        NasRoot ??= string.Empty;
        Files ??= [];
        Files.RemoveAll(f => f is null);
        foreach (var file in Files)
            file.Normalize();

        ManagedFolders ??= [];
        ManagedFolders.RemoveAll(f => f is null);
        foreach (var folder in ManagedFolders)
            folder.Normalize();
    }
}
