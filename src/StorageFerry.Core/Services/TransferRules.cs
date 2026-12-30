// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The files of the managed folders that StorageFerry never transfers (CLAUDE.md, rule 11; docs/rozbor_m4c.md, 2): those
/// that can run something – by the end of their name –, and those with a character that changes the direction of writing
/// in their name or in the name of a subfolder: with it a program can look like a document. The check shows them with the
/// reason and the writers refuse them. The managed files are not concerned, the user picks each of them in Settings.
/// </summary>
public static class TransferRules
{
    /// <summary>
    /// The extensions that Windows itself or Outlook takes for dangerous and newer types they do not know; README.md has
    /// the same list, a test compares them.
    /// </summary>
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Programs and installers
        ".exe", ".com", ".scr", ".pif", ".cpl", ".dll", ".ocx", ".msi", ".msp", ".mst", ".msu", ".msix", ".msixbundle",
        ".appx", ".appxbundle", ".appinstaller", ".application", ".gadget", ".ppkg", ".xbap", ".jar", ".jnlp", ".xll",
        ".wll", ".vsto", ".oxt",

        // Scripts
        ".bat", ".cmd", ".ps1", ".ps1xml", ".psm1", ".psd1", ".psc1", ".pssc", ".cdxml", ".vb", ".vbs", ".vbe", ".js",
        ".jse", ".ws", ".wsf", ".wsh", ".wsc", ".sct", ".hta", ".htc", ".pl", ".py", ".pyc", ".pyo", ".pyw", ".pyz",
        ".pyzw",

        // Shortcuts and links
        ".lnk", ".url", ".website", ".scf", ".library-ms", ".search-ms", ".searchconnector-ms", ".appref-ms",
        ".appcontent-ms", ".settingcontent-ms", ".rdp",

        // Help, settings, data queries
        ".chm", ".hlp", ".msc", ".reg", ".inf", ".theme", ".themepack", ".deskthemepack", ".diagcab", ".diagpkg",
        ".printerexport", ".webpnp", ".wsb", ".iqy", ".oqy", ".rqy", ".dqy", ".odc", ".udl", ".slk",

        // Disk images
        ".iso", ".img", ".vhd", ".vhdx",
    };

    /// <summary>For the test of the list in README.md.</summary>
    internal static IReadOnlySet<string> BlockedExtensions => Extensions;

    /// <summary>The file is not transferred in any direction.</summary>
    /// <param name="relativePath">Its path from the managed folder.</param>
    public static bool IsBlocked(string relativePath) => ExtensionOf(relativePath) is not null || IsFolderBlocked(relativePath);

    /// <summary>Nothing in the subfolder is transferred: only because of a character in its name, a folder "firma.com" is no program.</summary>
    /// <param name="relativePath">Its path from the managed folder.</param>
    public static bool IsFolderBlocked(string relativePath) => relativePath.Any(ChangesDirection);

    /// <summary>
    /// Why the file is not transferred, a sentence in the language of the application, or null. The type comes first: a
    /// program would not be transferred under another name either.
    /// </summary>
    /// <param name="relativePath">Its path from the managed folder.</param>
    public static string? ReasonOf(string relativePath) =>
        ExtensionOf(relativePath) is { } extension ? TextFormat.Format(Strings.FolderFile_BlockedType, extension) : ReasonOfName(relativePath);

    /// <summary>
    /// The text with the characters that change the direction of writing written out, e.g. "Faktura[U+202E]fdp.exe": as it
    /// is, the name would look like another one in the windows and in the log.
    /// </summary>
    public static string Visible(string text) =>
        text.Any(ChangesDirection)
            ? string.Concat(text.Select(character => ChangesDirection(character) ? $"[{CodeOf(character)}]" : character.ToString()))
            : text;

    /// <summary>
    /// The nine characters that embed, override or isolate a direction of writing. The marks U+200E, U+200F and U+061C are
    /// not among them: they hide nothing and Windows itself puts them into a copied date (docs/rozbor_m4c.md, 2.2).
    /// </summary>
    internal static bool ChangesDirection(char character) => character is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    /// <summary>A writer asks before it writes the file: one that is not transferred ends with <see cref="NotTransferredException"/>.</summary>
    internal static void EnsureFile(string managedFolder, string path)
    {
        if (ReasonOf(Path.GetRelativePath(managedFolder, path)) is { } reason)
            throw new NotTransferredException(reason);
    }

    /// <summary>The same for a folder created for a file: its files are not transferred because of its name, never because of its end.</summary>
    internal static void EnsureFolder(string managedFolder, string path)
    {
        if (ReasonOfName(Path.GetRelativePath(managedFolder, path)) is { } reason)
            throw new NotTransferredException(reason);
    }

    private static string? ReasonOfName(string relativePath)
    {
        var found = relativePath.FirstOrDefault(ChangesDirection);
        return found == default ? null : TextFormat.Format(Strings.FolderFile_BlockedName, CodeOf(found));
    }

    /// <summary>The extension from the list the name ends with; Windows drops spaces and dots at the end of a name.</summary>
    private static string? ExtensionOf(string relativePath) =>
        Extensions.TryGetValue(Path.GetExtension(relativePath.TrimEnd(' ', '.')), out var listed) ? listed : null;

    private static string CodeOf(char character) => string.Create(CultureInfo.InvariantCulture, $"U+{(int)character:X4}");
}
