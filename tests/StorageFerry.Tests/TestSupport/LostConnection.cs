// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;

namespace StorageFerry.Tests.TestSupport;

/// <summary>What Windows says about a place that is gone (M5).</summary>
public enum Outage
{
    /// <summary>Nothing: every read ends at its limit, as without the VPN.</summary>
    Hangs,

    /// <summary>A network error, at once. A lock file that cannot be opened looks like a document open by an unknown user.</summary>
    NetworkError,

    /// <summary>The disk is not connected: every file and folder is missing, the root too.</summary>
    DiskGone,
}

/// <summary>
/// The disk for the reads right before a write, but one place – the server, the PC or the NAS of the workspace – stops
/// answering when the test says so. All places of a workspace have the same root, the disk; which one is asked about, the
/// connection knows from the point right before the question (<see cref="At"/>, called by the fixture). A place on
/// <see cref="AnotherServer"/> does not answer from the start: only its name is used, nothing is looked for in the network.
/// </summary>
internal sealed class LostConnection(string place, Outage outage) : IFreshReader, IDisposable
{
    /// <summary>A shared folder on a server that is not there.</summary>
    public const string AnotherServer = @"\\mrtvy-server\sdileni";

    private const int NetworkNameDeleted = 64;

    private readonly FileSystemFreshReader _disk = new();
    private readonly ManualResetEventSlim _release = new();
    private volatile string? _asked;
    private volatile bool _lost = place.StartsWith(AnotherServer, StringComparison.OrdinalIgnoreCase);
    private int _failed;

    /// <summary>The limit of every read and question of the operation: short only for a place that lets it run out.</summary>
    public TimeSpan Limit { get; } = TimeSpan.FromSeconds(outage == Outage.Hangs ? 1 : 5);

    /// <summary>How many reads and questions the place did not answer – each of them waits for its limit when it hangs.</summary>
    public int Failed => _failed;

    /// <summary>From now on the place does not answer.</summary>
    public void Lose() => _lost = true;

    /// <summary>The place answers again.</summary>
    public void Restore() => _lost = false;

    /// <summary>An error of Windows as an exception, as the reads of the application give it.</summary>
    public static IOException WindowsError(int error) => new($"chyba {error}", unchecked((int)(0x80070000u | (uint)error)));

    /// <summary>The points right before the question whether a root answers.</summary>
    public void At(OperationPoint point, string path)
    {
        if (point is OperationPoint.FolderRootCheck or OperationPoint.FolderUploadFinalCheck)
            _asked = path;
    }

    /// <summary>For <see cref="ReachabilityCache"/>: whether the root or the folder exists.</summary>
    public bool Exists(string path) => IsGone(path) ? Fail(false) : Directory.Exists(path);

    public FileFacts ReadFacts(string path) => IsGone(path) ? FailOrMissing(FileFacts.Missing) : _disk.ReadFacts(path);

    public FoundLock? FindLock(string filePath)
    {
        if (!IsGone(filePath))
            return _disk.FindLock(filePath);

        // As FileSystemFreshReader: a lock file that cannot be opened counts as there, with an unknown user.
        var found = outage == Outage.NetworkError
            ? new FoundLock(LockApplication.LibreOffice, Path.Combine(Path.GetDirectoryName(filePath)!, LockDetector.LibreOfficeLockName(Path.GetFileName(filePath))), null)
            : null;
        return Fail(found);
    }

    public FileAttributes? ReadFolderAttributes(string folder) => IsGone(folder) ? FailOrMissing<FileAttributes?>(null) : _disk.ReadFolderAttributes(folder);

    public int? ReadInternetZone(string path) => IsGone(path) ? FailOrMissing<int?>(null) : _disk.ReadInternetZone(path);

    /// <summary>For the content the preparation of the download compares: without the disk the file is missing, which is an error too.</summary>
    public string ComputeHash(string path) => !IsGone(path) ? FileOps.ComputeHash(path)
        : outage == Outage.DiskGone ? throw Gone(path)
        : FailOrMissing(string.Empty);

    public void Dispose()
    {
        _release.Set();
        _release.Dispose();
    }

    private bool IsGone(string path)
    {
        if (!_lost)
            return false;

        var asked = string.Equals(path, Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase) ? _asked ?? path : path;
        return asked.Equals(place, StringComparison.OrdinalIgnoreCase) || asked.StartsWith(place + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private T FailOrMissing<T>(T missing) => outage == Outage.NetworkError ? throw Error() : Fail(missing);

    private IOException Error()
    {
        Interlocked.Increment(ref _failed);
        return WindowsError(NetworkNameDeleted);
    }

    private FileNotFoundException Gone(string path)
    {
        Interlocked.Increment(ref _failed);
        return new FileNotFoundException("Soubor chybí.", path);
    }

    /// <summary>The answer nobody waits for any more, or – not hanging – the answer at once.</summary>
    private T Fail<T>(T answer)
    {
        Interlocked.Increment(ref _failed);
        if (outage == Outage.Hangs)
            _release.Wait(TimeSpan.FromSeconds(30));
        return answer;
    }
}

/// <summary>
/// The disk for the check, where the content of the files comes from the connection; under one place it is counted and
/// after some files the connection is lost.
/// </summary>
internal sealed class ComparedContent(LostConnection connection, string place, int loseAfter) : DiskCheckReader
{
    private int _read;

    public int LoseAfter { get; set; } = loseAfter;

    /// <summary>How many files under the place were read, the one without an answer too.</summary>
    public int Read => _read;

    public override string ComputeHash(string path)
    {
        if (path.StartsWith(place + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && Interlocked.Increment(ref _read) > LoseAfter)
            connection.Lose();
        return connection.ComputeHash(path);
    }
}
