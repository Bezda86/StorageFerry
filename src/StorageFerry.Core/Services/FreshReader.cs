// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>
/// A lock file found right before a write by its name (docs/rozbor_m3.md, 22.4): the program, the path and the size and
/// time of the lock – null when it is there but could not be opened. Its content is not read; who has the document open
/// comes from what the check read (<see cref="ServerSyncService"/>).
/// </summary>
public sealed record FoundLock(LockApplication Application, string LockFilePath, FileFacts? Facts);

/// <summary>
/// Reads right before a write (docs/rozbor_m3.md, 5.2): the facts of a file through an open handle, the lock of a
/// document by the names of its lock files, whether a folder is a link – not through the caches of the SMB client for
/// paths and listings – and the mark "file from the internet". Always with shared access (CLAUDE.md, rule 4); the caller
/// adds the time limit. The tests give one that simulates a colleague.
/// </summary>
public interface IFreshReader
{
    /// <summary>Existence, size and time of the last change, from the file opened with shared access.</summary>
    FileFacts ReadFacts(string path);

    /// <summary>
    /// The lock file of the document next to it (LibreOffice first, then Office), each name opened only for its
    /// attributes; the content of the lock is never read (docs/rozbor_m3.md, 22.4). Or null.
    /// </summary>
    FoundLock? FindLock(string filePath);

    /// <summary>
    /// The attributes of a folder – a link has <see cref="FileAttributes.ReparsePoint"/> –, from the folder opened for
    /// reading, or null when it is missing (docs/rozbor_m4b.md, 3.4).
    /// </summary>
    FileAttributes? ReadFolderAttributes(string folder);

    /// <summary>
    /// The zone of the mark "file from the internet" of the file (<see cref="InternetMark.ReadZone"/>), or null without
    /// one. Only for a file that is going to be copied and for the window of the upload, never for the check.
    /// </summary>
    int? ReadInternetZone(string path);
}

/// <summary>The disk and the network: everything is opened with FileShare.ReadWrite | FileShare.Delete and closed at once.</summary>
public sealed class FileSystemFreshReader : IFreshReader
{
    private const FileShare Shared = FileShare.ReadWrite | FileShare.Delete;

    /// <summary>
    /// Through a file opened for reading, as approved in 5.2: the SMB client asks the server when such a file is opened
    /// and the answer carries the time and the size. Whether it does the same for an open only for the attributes, the
    /// documentation does not say (docs/rozbor_m3.md, 22.8) – and the documents need no such open: LibreOffice and Excel
    /// are not hindered when a document is read (22.1).
    /// </summary>
    public FileFacts ReadFacts(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, Shared);
            return new FileFacts(true, RandomAccess.GetLength(handle), File.GetLastWriteTimeUtc(handle));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return FileFacts.Missing;
        }
    }

    public FoundLock? FindLock(string filePath)
    {
        var folder = Path.GetDirectoryName(filePath);
        var name = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(name))
            return null;

        foreach (var (application, lockName) in LockNames(name))
        {
            var lockPath = Path.Combine(folder, lockName);
            try
            {
                var facts = FileOps.ReadAttributes(lockPath);
                if (facts.Exists)
                    return new FoundLock(application, lockPath, facts);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The lock is there but cannot be opened (being deleted on a server): it still counts, with an unknown user (reference).
                return new FoundLock(application, lockPath, null);
            }
        }

        return null;
    }

    public FileAttributes? ReadFolderAttributes(string folder) => FileOps.ReadFolderAttributes(folder);

    public int? ReadInternetZone(string path) => InternetMark.ReadZone(path);

    /// <summary>Names of the lock files of the document in the order of <see cref="LockDetector.Find"/>.</summary>
    private static IEnumerable<(LockApplication Application, string Name)> LockNames(string fileName)
    {
        yield return (LockApplication.LibreOffice, LockDetector.LibreOfficeLockName(fileName));
        foreach (var owner in LockDetector.OfficeOwnerFileNames(fileName))
            yield return (LockApplication.MicrosoftOffice, owner);
    }
}
