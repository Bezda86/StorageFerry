// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Models;

/// <summary>
/// Managed folder of a group (docs/slozky.md, Spravované složky; docs/rozbor_m3b.md, 3.1): a folder directly in the main
/// folder on the server that is transferred whole – with its subfolders and all files, without backups. On the PC and
/// on the NAS it lies directly in the root folder of the group under the same name (<see cref="GroupFolders.ManagedFolderPath"/>).
/// </summary>
public sealed class ManagedFolder
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Name of the folder: one level, without separators (AppSettings.Validate).</summary>
    public string Name { get; set; } = string.Empty;

    public ManagedFolder Clone() => (ManagedFolder)MemberwiseClone();

    /// <summary>Makes a folder read from a hand-edited settings.json safe to use.</summary>
    internal void Normalize() => Name ??= string.Empty;
}
