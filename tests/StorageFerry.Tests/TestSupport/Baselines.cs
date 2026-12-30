// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// Baselines of the tests, recorded the way the download of M3 will record them (docs/rozbor_m2.md, 2.2): the version
/// from the server is copied to Current and Working with its time, and the baseline records the server (time, size,
/// SHA-256) and both copies with the times read back from their folders. Only in a <see cref="TempWorkspace"/>.
/// </summary>
internal static class Baselines
{
    /// <summary>Like a download: copies and records. The folder names are the English defaults (Current, Working).</summary>
    public static void Download(FolderGroup group, TrackedFile file, SyncStateData state, string current = "Current", string working = "Working")
    {
        var server = Path.Combine(group.ServerRoot, file.FileName);
        foreach (var copy in new[] { Path.Combine(group.PcRoot, working, file.FileName), Path.Combine(group.PcRoot, current, file.FileName) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(server, copy, overwrite: true);
            File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(server));
        }

        Record(group, file, state, current, working);
    }

    /// <summary>Records the baseline from the files as they are now.</summary>
    public static void Record(FolderGroup group, TrackedFile file, SyncStateData state, string current = "Current", string working = "Working")
    {
        var server = new FileInfo(Path.Combine(group.ServerRoot, file.FileName));
        var workingCopy = new FileInfo(Path.Combine(group.PcRoot, working, file.FileName));
        var currentCopy = new FileInfo(Path.Combine(group.PcRoot, current, file.FileName));
        var baseline = state.Get(file.Id);
        baseline.ServerLastWriteUtc = server.LastWriteTimeUtc;
        baseline.ServerLength = server.Length;
        baseline.BaseHash = FileOps.ComputeHash(server.FullName);
        baseline.PcLastWriteUtc = workingCopy.Exists ? workingCopy.LastWriteTimeUtc : null;
        baseline.PcLength = workingCopy.Exists ? workingCopy.Length : null;
        baseline.CurrentLastWriteUtc = currentCopy.Exists ? currentCopy.LastWriteTimeUtc : null;
        baseline.CurrentLength = currentCopy.Exists ? currentCopy.Length : null;
        baseline.LastDownloadUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Like a download of a managed folder (docs/rozbor_m3b.md, 4.1): the file from the server is copied into the folder
    /// on the PC with its time, and the baseline records both sides and the SHA-256.
    /// </summary>
    public static void DownloadFolderFile(FolderGroup group, ManagedFolder folder, string relativePath, SyncStateData state)
    {
        var server = Path.Combine(group.ServerRoot, folder.Name, relativePath);
        var pc = Path.Combine(group.PcRoot, folder.Name, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(pc)!);
        File.Copy(server, pc, overwrite: true);
        File.SetLastWriteTimeUtc(pc, File.GetLastWriteTimeUtc(server));
        RecordFolderFile(group, folder, relativePath, state);
    }

    /// <summary>Records the baseline of a file of a managed folder from both sides as they are now.</summary>
    public static void RecordFolderFile(FolderGroup group, ManagedFolder folder, string relativePath, SyncStateData state)
    {
        var server = new FileInfo(Path.Combine(group.ServerRoot, folder.Name, relativePath));
        var pc = new FileInfo(Path.Combine(group.PcRoot, folder.Name, relativePath));
        state.GetFolder(folder.Id).Files[relativePath] = new FolderFileBaseline
        {
            ServerLastWriteUtc = server.LastWriteTimeUtc,
            ServerLength = server.Length,
            PcLastWriteUtc = pc.LastWriteTimeUtc,
            PcLength = pc.Length,
            Hash = FileOps.ComputeHash(pc.FullName),
        };
        state.GetFolder(folder.Id).LastDownloadUtc = DateTime.UtcNow;
    }
}
