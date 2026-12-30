// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;

namespace StorageFerry.Core.Services;

/// <summary>A file or a subfolder in the listing of a folder: its name, size (0 for a folder), time of the last change and attributes.</summary>
public sealed record FolderEntry(string Name, long Length, DateTime LastWriteTimeUtc, FileAttributes Attributes)
{
    public bool IsHiddenOrSystem => (Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    /// <summary>A junction or a symbolic link (docs/rozbor_m3b.md, 4.2): never followed.</summary>
    public bool IsLink => (Attributes & FileAttributes.ReparsePoint) != 0;
}

/// <summary>
/// Files directly in one folder, read once per round of the check (docs/rozbor_m2.md, 4.1): the locks of the documents
/// and the unmanaged files are found in it. The listing of a folder of a managed folder has its subfolders too
/// (<see cref="ICheckReader.ListDirectory"/>, docs/rozbor_m3b.md, 4.2); the listing of the folders of the files has none.
/// </summary>
public sealed class FolderListing
{
    private readonly Dictionary<string, FolderEntry> _byName;

    public FolderListing(string folder, IEnumerable<FolderEntry> files, IEnumerable<FolderEntry>? subfolders = null)
    {
        ArgumentNullException.ThrowIfNull(files);

        Folder = folder;
        Files = files.ToList();
        Subfolders = subfolders?.ToList() ?? [];
        _byName = new Dictionary<string, FolderEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Files)
            _byName.TryAdd(file.Name, file);
    }

    public string Folder { get; }

    public IReadOnlyList<FolderEntry> Files { get; }

    /// <summary>Subfolders directly in the folder, hidden ones too; empty in a listing of files only.</summary>
    public IReadOnlyList<FolderEntry> Subfolders { get; }

    public IEnumerable<string> Names => Files.Select(file => file.Name);

    /// <summary>The file of the name (case does not matter, as on Windows), or null.</summary>
    public FolderEntry? Find(string name) => _byName.GetValueOrDefault(name);

    /// <summary>
    /// Files that belong to no managed file of the group (docs/slozky.md, Nespravované soubory; docs/rozbor_m2.md, 8):
    /// not the managed files (active or not), not the locks of documents, not hidden or system files (desktop.ini,
    /// Thumbs.db), not the temporary files *.tmp of LibreOffice and Office. Sorted by name.
    /// </summary>
    public IReadOnlyList<string> Unmanaged(IEnumerable<string> managedFileNames)
    {
        ArgumentNullException.ThrowIfNull(managedFileNames);

        var managed = new HashSet<string>(managedFileNames.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()), StringComparer.OrdinalIgnoreCase);
        return Files
            .Where(file => !managed.Contains(file.Name)
                && !LockDetector.IsLockFileName(file.Name)
                && !file.IsHiddenOrSystem
                && !file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            .Select(file => file.Name)
            .Order(StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true))
            .ToList();
    }

    /// <summary>
    /// Temporary files of the application older than <see cref="TempFiles.LeftoverAfter"/> – left by an interrupted
    /// download or upload (docs/rozbor_m3.md, 6.2 C). Younger ones may belong to an upload running on another computer.
    /// </summary>
    public IReadOnlyList<string> LeftoverTemps(DateTime nowUtc) =>
        Files
            .Where(file => TempFiles.IsTempFileName(file.Name) && nowUtc - file.LastWriteTimeUtc > TempFiles.LeftoverAfter)
            .Select(file => file.Name)
            .Order(StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true))
            .ToList();
}
