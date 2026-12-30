// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Services;

/// <summary>
/// What a managed folder leaves out (docs/rozbor_m3b.md, 4.3): skipped files and folders are not transferred, counted
/// as files or compared – the window Folder files only shows how many there are. The list is the same for the server,
/// the PC and the NAS. The locks of documents are skipped too; the check uses them as locks of their documents.
/// </summary>
public static class FolderTreeFilter
{
    /// <summary>Files of Windows, macOS and the NAS that may lack the attribute Hidden (a copy from another system, Samba).</summary>
    private static readonly HashSet<string> SkippedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Thumbs.db", "ehthumbs.db", "ehthumbs_vista.db", "desktop.ini", ".DS_Store",
    };

    /// <summary>Temporary files (also ~*.tmp of Office and the own *.sf-xxxxxxxx.tmp) and unfinished downloads.</summary>
    private static readonly string[] SkippedExtensions = [".tmp", ".part", ".crdownload"];

    /// <summary>Recycle bins and thumbnails of Windows and the NAS (.wdmc: some NAS devices) and folders of macOS.</summary>
    private static readonly HashSet<string> SkippedFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$RECYCLE.BIN", "System Volume Information", ".recycle", "#recycle", "@eaDir", ".@__thumb", ".wdmc",
        ".AppleDouble", ".TemporaryItems", ".Trashes", ".Spotlight-V100", ".fseventsd", "Network Trash Folder", "Temporary Items",
    };

    /// <summary>The file is left out: a link, hidden or system, a known helper file, a lock, a temporary file.</summary>
    public static bool SkipsFile(FolderEntry file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return file.IsLink
            || file.IsHiddenOrSystem
            || SkippedFileNames.Contains(file.Name)
            || file.Name.StartsWith("._", StringComparison.Ordinal)
            || LockDetector.IsLockFileName(file.Name)
            || SkippedExtensions.Any(extension => file.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The folder is left out with all it contains: a link, hidden or system, a recycle bin or a folder of thumbnails.</summary>
    public static bool SkipsFolder(FolderEntry folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        return folder.IsLink || folder.IsHiddenOrSystem || SkippedFolderNames.Contains(folder.Name);
    }
}
