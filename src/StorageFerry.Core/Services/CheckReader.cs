// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Services;

/// <summary>Whether the file exists, its size and time of the last change.</summary>
public readonly record struct FileFacts(bool Exists, long Length, DateTime LastWriteTimeUtc)
{
    public static FileFacts Missing => new(false, 0, default);
}

/// <summary>
/// Everything the check reads from the disk and the network (docs/rozbor_m2.md, 9) – and nothing else; it never writes.
/// The check calls it off the thread of the window and with a time limit. The tests give one that hangs or counts.
/// </summary>
public interface ICheckReader
{
    /// <summary>Files directly in the folder, hidden ones too (the owner files of Office are hidden).</summary>
    FolderListing ListFolder(string folder);

    /// <summary>
    /// Files and subfolders directly in a folder of a managed folder, hidden ones too (docs/rozbor_m3b.md, 4.2). A folder
    /// that cannot be read throws – an empty listing would make its files look deleted.
    /// </summary>
    FolderListing ListDirectory(string folder);

    /// <summary>Existence, size and time of the file, read from the file itself (not from the listing of its folder).</summary>
    FileFacts ReadFacts(string path);

    /// <summary>SHA-256 of the content, read with shared access.</summary>
    string ComputeHash(string path);

    /// <summary>The Subject of the document, or null when it has none; an exception when the document cannot be read.</summary>
    string? ReadSubject(string path);

    /// <summary>Content of a lock file, read with shared access.</summary>
    byte[] ReadLockFile(string path);

    /// <summary>
    /// Whether a link – a junction, a mounted volume or a symbolic link – is in place of the folder (CLAUDE.md, rule 10);
    /// a missing folder is none. Asked by the path; right before a write the writers look into the folder itself
    /// (<see cref="IFreshReader.ReadFolderAttributes"/>).
    /// </summary>
    bool IsLink(string folder);
}

/// <summary>The disk and the network through the read-only helpers of <see cref="FileOps"/> (CLAUDE.md, rules 4 and 6).</summary>
public sealed class FileSystemCheckReader : ICheckReader
{
    private static readonly EnumerationOptions AllFilesOfFolder = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        MatchType = MatchType.Simple,
    };

    /// <summary>The same with an error when the folder cannot be read: access denied must not look like an empty folder.</summary>
    private static readonly EnumerationOptions AllEntriesOfFolder = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        MatchType = MatchType.Simple,
    };

    public FolderListing ListFolder(string folder) =>
        new(folder, new DirectoryInfo(folder).EnumerateFiles("*", AllFilesOfFolder)
            .Select(file => new FolderEntry(file.Name, file.Length, file.LastWriteTimeUtc, file.Attributes)));

    public FolderListing ListDirectory(string folder)
    {
        var files = new List<FolderEntry>();
        var subfolders = new List<FolderEntry>();
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", AllEntriesOfFolder))
        {
            if (entry is FileInfo file)
                files.Add(new FolderEntry(file.Name, file.Length, file.LastWriteTimeUtc, file.Attributes));
            else
                subfolders.Add(new FolderEntry(entry.Name, 0, entry.LastWriteTimeUtc, entry.Attributes));
        }
        return new FolderListing(folder, files, subfolders);
    }

    public FileFacts ReadFacts(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileFacts(true, info.Length, info.LastWriteTimeUtc) : FileFacts.Missing;
    }

    public string ComputeHash(string path) => FileOps.ComputeHash(path);

    public string? ReadSubject(string path) => DocumentInfoReader.ReadSubject(path);

    public byte[] ReadLockFile(string path) => FileOps.ReadAllBytesShared(path, LockDetector.MaxLockFileLength);

    public bool IsLink(string folder)
    {
        try
        {
            return (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
