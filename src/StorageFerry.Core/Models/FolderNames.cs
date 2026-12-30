// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Localization;

namespace StorageFerry.Core.Models;

/// <summary>
/// Names of the subfolders, the same for all folder groups (docs/slozky.md): Backup on the server; Current, Working,
/// Backup and Archive on the PC and on the NAS. Saved in settings.json; a changed name applies from saving on and
/// existing folders are not renamed.
/// </summary>
public sealed class FolderNames
{
    public string ServerBackup { get; set; } = string.Empty;

    public string Current { get; set; } = string.Empty;

    public string Working { get; set; } = string.Empty;

    public string Backup { get; set; } = string.Empty;

    public string Archive { get; set; } = string.Empty;

    /// <summary>
    /// Default names in the given language – the texts Folder_* of Strings*.resx (Záloha, Aktuální, Pracovní, Záloha,
    /// Archiv in Czech). They apply until the settings are saved for the first time.
    /// </summary>
    public static FolderNames Defaults(AppLanguage language)
    {
        ArgumentNullException.ThrowIfNull(language);

        return new FolderNames
        {
            ServerBackup = Text(nameof(Strings.Folder_ServerBackup), language),
            Current = Text(nameof(Strings.Folder_Current), language),
            Working = Text(nameof(Strings.Folder_Working), language),
            Backup = Text(nameof(Strings.Folder_Backup), language),
            Archive = Text(nameof(Strings.Folder_Archive), language),
        };
    }

    /// <summary>The name of the folder of the given kind; empty for the main folder and the root folders.</summary>
    public string NameOf(FolderKind kind) => kind switch
    {
        FolderKind.ServerBackup => ServerBackup,
        FolderKind.Current => Current,
        FolderKind.Working => Working,
        FolderKind.Backup => Backup,
        FolderKind.Archive => Archive,
        _ => string.Empty,
    };

    public FolderNames Clone() => (FolderNames)MemberwiseClone();

    /// <summary>Replaces null texts from a hand-edited settings.json by empty ones.</summary>
    internal void Normalize()
    {
        ServerBackup ??= string.Empty;
        Current ??= string.Empty;
        Working ??= string.Empty;
        Backup ??= string.Empty;
        Archive ??= string.Empty;
    }

    private static string Text(string key, AppLanguage language) =>
        Strings.ResourceManager.GetString(key, language.Culture) ?? string.Empty;
}
