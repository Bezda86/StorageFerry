// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>
/// One managed folder for the check (docs/rozbor_m3b.md, 2): its group, the folder names and the paths – the managed
/// folder on the server directly in the main folder, on the PC (in the temporary mode on the NAS) directly in the root
/// folder of the group, and the mirror on the NAS. Only text: nothing is checked or created.
/// </summary>
public sealed class FolderCheckItem
{
    public FolderCheckItem(FolderGroup group, ManagedFolder folder, FolderNames names, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(names);

        Group = group;
        Folder = folder;
        Names = names;
        WorkingFoldersOnNas = workingFoldersOnNas;

        var folders = GroupFolders.For(group, names);
        ServerMainFolder = folders.PathOf(FolderPlace.Server, FolderKind.ServerMain);
        ServerFolder = folders.ManagedFolderPath(FolderPlace.Server, folder.Name);
        WorkingRoot = folders.PathOf(FolderPlace.Pc, FolderKind.Root);
        PcFolder = folders.ManagedFolderPath(FolderPlace.Pc, folder.Name);
        NasFolder = folders.HasNas && !workingFoldersOnNas ? folders.ManagedFolderPath(FolderPlace.Nas, folder.Name) : null;
    }

    public FolderGroup Group { get; }

    public ManagedFolder Folder { get; }

    public FolderNames Names { get; }

    /// <summary>Temporary mode: the side "PC" lies on the NAS (texts with NAS, NAS unavailable).</summary>
    public bool WorkingFoldersOnNas { get; }

    public string GroupName => AppSettings.NameOf(Group);

    /// <summary>Name of the managed folder, e.g. "Originals".</summary>
    public string Name => Folder.Name.Trim();

    /// <summary>Main folder of the group on the server.</summary>
    public string? ServerMainFolder { get; }

    /// <summary>The managed folder on the server.</summary>
    public string? ServerFolder { get; }

    /// <summary>Root folder of the working folders (on the PC, in the temporary mode on the NAS).</summary>
    public string? WorkingRoot { get; }

    /// <summary>The managed folder on the PC (in the temporary mode on the NAS).</summary>
    public string? PcFolder { get; }

    /// <summary>The managed folder on the NAS as a mirror (M4); null without a root folder on the NAS and in the temporary mode.</summary>
    public string? NasFolder { get; }

    /// <summary>All paths could be derived; otherwise the settings were edited by hand and the folder gets the status Error.</summary>
    public bool HasValidPaths => ServerMainFolder is not null && ServerFolder is not null && WorkingRoot is not null && PcFolder is not null;

    /// <summary>The managed folders of the settings: the groups in their order, in each group its folders.</summary>
    public static IReadOnlyList<FolderCheckItem> ManagedFolders(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var names = settings.EffectiveFolderNames;
        return settings.Groups
            .SelectMany(group => group.ManagedFolders.Select(folder => new FolderCheckItem(group, folder, names, settings.WorkingFoldersOnNas)))
            .ToList();
    }
}
