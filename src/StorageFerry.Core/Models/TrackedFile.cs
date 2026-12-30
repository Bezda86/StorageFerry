// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.Json.Serialization;

namespace StorageFerry.Core.Models;

/// <summary>
/// Managed file of a folder group: only its name with the extension. It lies directly in the main folder of the group
/// on the server; its paths on the PC and on the NAS follow from the folders of the group (<see cref="GroupFolders"/>).
/// </summary>
public sealed class TrackedFile
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Inactive files stay in the list, but the application does not show or synchronize them.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Name shown in the lists. When it is empty, the file name is used.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Name of the file with its extension, as on the server ("Seznam nářadí.ods").</summary>
    public string FileName { get; set; } = string.Empty;

    [JsonIgnore]
    public string EffectiveName => string.IsNullOrWhiteSpace(DisplayName) ? FileName.Trim() : DisplayName.Trim();

    public TrackedFile Clone() => (TrackedFile)MemberwiseClone();

    /// <summary>Replaces null texts from a hand-edited settings.json by empty ones.</summary>
    internal void Normalize()
    {
        DisplayName ??= string.Empty;
        FileName ??= string.Empty;
    }
}
