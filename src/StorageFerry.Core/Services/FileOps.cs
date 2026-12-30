// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace StorageFerry.Core.Services;

/// <summary>
/// Helper operations with files and folders: checks of folders and reads with a time limit, reading with shared access,
/// the attributes of a file without its content and of a folder, the SHA-256 of a file and the comparison of times.
/// </summary>
public static class FileOps
{
    private const int BufferSize = 81920;

    // CreateFileW: only the attributes, never data (docs/rozbor_m3.md, 22.4), and only a file that exists; a folder for
    // reading, itself and not where a link leads (docs/rozbor_m4b.md, 3.4).
    private const uint FileReadAttributes = 0x80;
    private const uint FileListDirectory = 0x1;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;

    /// <summary>Longer paths need the prefix \\?\ for CreateFileW (MAX_PATH with the terminating null).</summary>
    private const int MaxShortPath = 260;

    /// <summary>
    /// Tolerance of the comparison of times of the last change (reference): FAT and exFAT keep the time in steps of two
    /// seconds, Samba on a NAS may round it.
    /// </summary>
    public static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(2);

    /// <summary>The two times of the last change are the same within <see cref="TimeTolerance"/>.</summary>
    public static bool TimesEqual(DateTime a, DateTime b) => (a - b).Duration() < TimeTolerance;

    /// <summary>
    /// Finds out whether the folder exists, but waits at most the given time – a network path without VPN
    /// would otherwise block for tens of seconds (CLAUDE.md, rule 6). Not answered in time means false.
    /// </summary>
    public static Task<bool> DirectoryExistsAsync(string? directory, TimeSpan timeout) =>
        DirectoryExistsAsync(directory, timeout, Directory.Exists);

    /// <summary>The same with the check given by the caller, so the tests can simulate a path that hangs.</summary>
    internal static async Task<bool> DirectoryExistsAsync(string? directory, TimeSpan timeout, Func<string, bool> probe)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return false;

        var check = Task.Run(() => probe(directory));
        var finished = await Task.WhenAny(check, Task.Delay(timeout)).ConfigureAwait(false);
        return finished == check && check.IsCompletedSuccessfully && check.Result;
    }

    /// <summary>
    /// Finds out whether the folder exists, missing or not answering within the time limit (CLAUDE.md, rule 6).
    /// The check runs on the thread pool; a check that Windows has already started finishes by itself and changes nothing.
    /// Whether the root of the path answers is the business of <see cref="ReachabilityCache"/>.
    /// </summary>
    public static Task<DirectoryState> ProbeDirectoryAsync(string directory, TimeSpan timeout) =>
        ProbeDirectoryAsync(directory, timeout, Directory.Exists);

    /// <summary>The same with the check given by the caller, so the tests can simulate a path that hangs.</summary>
    internal static async Task<DirectoryState> ProbeDirectoryAsync(string directory, TimeSpan timeout, Func<string, bool> probe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var check = Task.Run(() => probe(directory));
        var finished = await Task.WhenAny(check, Task.Delay(timeout)).ConfigureAwait(false);
        if (finished != check || !check.IsCompletedSuccessfully)
            return DirectoryState.Unavailable;

        return check.Result ? DirectoryState.Exists : DirectoryState.Missing;
    }

    /// <summary>
    /// Runs a read of the disk or the network on the thread pool and waits for it at most the given time; a read that
    /// does not finish in time gives <see cref="TimeoutException"/> (CLAUDE.md, rule 6). Windows finishes the read by
    /// itself later – it only reads, and its result is thrown away.
    /// </summary>
    public static Task<T> WithTimeoutAsync<T>(Func<T> read, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        return Task.Run(read, CancellationToken.None).WaitAsync(timeout, cancellationToken);
    }

    /// <summary>
    /// Opens the file for reading with shared access (CLAUDE.md, rule 4): a colleague or LibreOffice may keep it open,
    /// write to it and even delete it meanwhile, nobody is blocked. Every read of the content of a file goes through here.
    /// </summary>
    public static FileStream OpenShared(string path, bool useAsync = false) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize, useAsync);

    /// <summary>Reads at most <paramref name="maxLength"/> bytes from the start of the file with shared access.</summary>
    public static byte[] ReadAllBytesShared(string path, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);

        using var stream = OpenShared(path);
        var buffer = new byte[maxLength];
        var total = 0;
        while (total < maxLength)
        {
            var read = stream.Read(buffer, total, maxLength - total);
            if (read == 0)
                break;
            total += read;
        }
        return buffer[..total];
    }

    /// <summary>
    /// Existence, size and time of the last change, from the file opened only for its attributes (docs/rozbor_m3.md,
    /// 22.4): the content is not read and the open does not count for sharing – it blocks nobody, not even a program that
    /// wants the file alone, and the file can be renamed or deleted meanwhile (CLAUDE.md, rule 4). For the lock files
    /// right before a write: the SMB client of Windows may keep a file it read open on the server for about 11 s after it
    /// was closed, and LibreOffice on another computer then cannot delete its lock and create it again (22.2, 22.5).
    /// A missing file or folder is <see cref="FileFacts.Missing"/>; any other error throws.
    /// </summary>
    public static FileFacts ReadAttributes(string path)
    {
        using var handle = OpenAttributes(path);
        return handle is null ? FileFacts.Missing : new FileFacts(true, RandomAccess.GetLength(handle), File.GetLastWriteTimeUtc(handle));
    }

    /// <summary>
    /// The file opened only for its attributes (FILE_READ_ATTRIBUTES; sharing of reading, writing and deleting), or null
    /// when it or its folder is missing. Access denied (also a file being deleted on a server) is
    /// <see cref="UnauthorizedAccessException"/>, other errors <see cref="IOException"/>.
    /// </summary>
    internal static SafeFileHandle? OpenAttributes(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var handle = CreateFileW(ExtendedPath(path), FileReadAttributes, (uint)(FileShare.ReadWrite | FileShare.Delete), IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        return OpenedOrNull(handle, Marshal.GetLastPInvokeError(), path);
    }

    /// <summary>
    /// The attributes of a folder, or null when it is missing, from the folder opened for reading (docs/rozbor_m4b.md,
    /// 3.4): whether it is a link must be known right before a write, and a query by the path may be answered from the
    /// cache of the SMB client, up to 10 s old. The link itself is opened, not its target, so a link that leads nowhere
    /// is recognized too. That holds for the last name of the path only – links above it are followed, so the caller looks
    /// at the folders one by one. The open blocks nobody (CLAUDE.md, rule 4). Access denied is
    /// <see cref="UnauthorizedAccessException"/>, other errors <see cref="IOException"/>.
    /// </summary>
    public static FileAttributes? ReadFolderAttributes(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var handle = CreateFileW(ExtendedPath(path), FileListDirectory | FileReadAttributes, (uint)(FileShare.ReadWrite | FileShare.Delete), IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        using var opened = OpenedOrNull(handle, Marshal.GetLastPInvokeError(), path);
        return opened is null ? null : File.GetAttributes(opened);
    }

    /// <summary>The handle of CreateFileW, null when the file or its folder is missing, or the error as an exception.</summary>
    private static SafeFileHandle? OpenedOrNull(SafeFileHandle handle, int error, string path)
    {
        if (!handle.IsInvalid)
            return handle;

        handle.Dispose();
        if (error is ErrorFileNotFound or ErrorPathNotFound)
            return null;

        var message = $"{new Win32Exception(error).Message} {path}";
        throw error == ErrorAccessDenied
            ? new UnauthorizedAccessException(message)
            : new IOException(message, unchecked((int)(0x80070000u | (uint)error)));
    }

    /// <summary>
    /// The full path, with the prefix \\?\ (\\?\UNC\ for a network path) when it is too long for CreateFileW – without
    /// it a long path would look missing, and a lock in a deep folder would be overlooked. .NET adds it the same way.
    /// </summary>
    internal static string ExtendedPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length < MaxShortPath || full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal))
            return full;

        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    /// <summary>
    /// SHA-256 of the content as upper-case hex. The file is read with shared access (CLAUDE.md, rule 4), so a file
    /// open in LibreOffice or by a colleague can be read and nobody is blocked.
    /// </summary>
    public static async Task<string> ComputeHashAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = OpenShared(path, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// The same with a limit on every block instead of the whole file (docs/rozbor_m3.md, 11): a large file on a slow
    /// network is read to its end, a file that stops answering ends with <see cref="NoProgressException"/>.
    /// </summary>
    public static async Task<string> ComputeHashAsync(string path, TimeSpan noProgress, CancellationToken cancellationToken = default)
    {
        await using var stream = OpenShared(path, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        while (true)
        {
            var read = await LimitBlockAsync(token => stream.ReadAsync(buffer, token), noProgress, path, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// Runs one read or write of a block with the time limit: when no block moves for <paramref name="limit"/>, the
    /// operation is cancelled and <see cref="NoProgressException"/> stops the copy (docs/rozbor_m3.md, 11).
    /// </summary>
    internal static async Task<int> LimitBlockAsync(Func<CancellationToken, ValueTask<int>> io, TimeSpan limit, string path, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            return await io(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new NoProgressException(path, limit);
        }
    }

    /// <summary>The same synchronously, for a read inside <see cref="WithTimeoutAsync{T}"/>.</summary>
    public static string ComputeHash(string path)
    {
        using var stream = OpenShared(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);
}
