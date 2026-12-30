// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>A new temporary file: its path and the SHA-256 and the size of what was written into it.</summary>
public sealed record WrittenTemp(string Path, string Hash, long Length);

/// <summary>A copy did not move on for the time limit (docs/rozbor_m3.md, 11): no block was transferred.</summary>
public sealed class NoProgressException(string path, TimeSpan limit)
    : IOException($"No progress for {ServerSyncService.Seconds(limit)} s: {path}")
{
    public string FilePath { get; } = path;

    public TimeSpan Limit { get; } = limit;
}

/// <summary>The content read back is not the content that should be there (docs/rozbor_m3.md, 6.3).</summary>
public sealed class HashMismatchException(string path) : IOException($"The SHA-256 of the copy does not match: {path}")
{
    public string FilePath { get; } = path;
}

/// <summary>
/// The primitives that write files for the download, the upload and the synchronization to the NAS (docs/rozbor_m3.md, 6):
/// a new temporary file written with WriteThrough and Flush(true) – on the server and the NAS the data are on the disk
/// before the file is used –, its SHA-256 read back, the rename onto the target, a folder of one level and the deletion of
/// a temporary file of the application. Only the writers use them: <see cref="RootedWriter"/> with the writers of the
/// working folders and of the NAS, the two writers of the server and <see cref="LocalTemp"/>.
/// </summary>
internal static class FileWriting
{
    private const int BufferSize = 81920;
    private const int ErrorAlreadyExists = 183;

    /// <summary>
    /// Copies the stream into a new file (never over an existing one) with WriteThrough, calls Flush(true) before it
    /// closes it and then gives it the mark of its source (CLAUDE.md, rule 13) and the time of the last change – in this
    /// order, the mark changes the time. Every read and write of a block may take at most <paramref name="noProgress"/>.
    /// On any error the file it created is deleted again – when that fails too (the connection is gone), the log says where
    /// it is; a file that was already there is never touched.
    /// </summary>
    /// <param name="source">The content.</param>
    /// <param name="path">The new file.</param>
    /// <param name="lastWriteUtc">The time of the last change the file gets; null leaves the time of the write.</param>
    /// <param name="mark">The mark of the source, read before its content was opened (<see cref="InternetMarks.OfAsync"/>); null without one.</param>
    /// <param name="noProgress">The limit of one block.</param>
    /// <param name="log">Told about a file that stayed after an error; null when nobody has to delete it by hand.</param>
    /// <param name="cancellationToken">Ends the copy.</param>
    public static async Task<WrittenTemp> WriteNewAsync(Stream source, string path, DateTime? lastWriteUtc, CopiedMark? mark, TimeSpan noProgress, AppLog? log, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long length = 0;
        var created = false;
        try
        {
            await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                created = true;
                var buffer = new byte[BufferSize];
                while (true)
                {
                    var read = await FileOps.LimitBlockAsync(token => source.ReadAsync(buffer, token), noProgress, path, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    hash.AppendData(buffer, 0, read);
                    await FileOps.LimitBlockAsync(async token => { await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false); return 0; }, noProgress, path, cancellationToken).ConfigureAwait(false);
                    length += read;
                }

                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
                target.Flush(flushToDisk: true);
            }

            if (mark is not null)
                await WriteMarkAsync(path, mark, noProgress, cancellationToken).ConfigureAwait(false);
            if (lastWriteUtc is { } time)
                File.SetLastWriteTimeUtc(path, time);

            return new WrittenTemp(path, Convert.ToHexString(hash.GetHashAndReset()), length);
        }
        catch
        {
            if (created && !TryDeleteOwn(path))
                log?.Warning(TextFormat.Format(Strings.Log_TempNotDeleted, path));
            throw;
        }
    }

    /// <summary>The mark next to the content of the new file, on the disk like the content. A target that cannot keep it has the copy without it.</summary>
    private static async Task WriteMarkAsync(string path, CopiedMark mark, TimeSpan noProgress, CancellationToken cancellationToken)
    {
        try
        {
            mark.BeforeWrite?.Invoke(path);
            await using var target = new FileStream(InternetMark.PathOf(path), FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.WriteThrough | FileOptions.Asynchronous);
            await FileOps.LimitBlockAsync(async token =>
            {
                await target.WriteAsync(InternetMark.ContentOf(mark.Zone), token).ConfigureAwait(false);
                await target.FlushAsync(token).ConfigureAwait(false);
                return 0;
            }, noProgress, path, cancellationToken).ConfigureAwait(false);
            target.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is (IOException and not NoProgressException) or UnauthorizedAccessException)
        {
            mark.Lost(ex.Message);
        }
    }

    /// <summary>SHA-256 of the file read with shared access (CLAUDE.md, rule 4), with the limit on every block.</summary>
    public static Task<string> HashAsync(string path, TimeSpan noProgress, CancellationToken cancellationToken) =>
        FileOps.ComputeHashAsync(path, noProgress, cancellationToken);

    /// <summary>Checks the file read back against the expected SHA-256; a difference is <see cref="HashMismatchException"/>.</summary>
    public static async Task VerifyAsync(string path, string expectedHash, TimeSpan noProgress, CancellationToken cancellationToken)
    {
        var actual = await HashAsync(path, noProgress, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new HashMismatchException(path);
    }

    /// <summary>
    /// Renames the temporary file onto the target – with the overwrite only when asked. Windows does it whole or not at
    /// all; a target held open by another program makes it fail and stay as it was (docs/rozbor_m3.md, 5.3).
    /// </summary>
    public static void Rename(string temporary, string target, bool overwrite)
    {
        EnsureTemporary(temporary);
        File.Move(temporary, target, overwrite);
    }

    /// <summary>
    /// Deletes a temporary file of the application (docs/rozbor_m3.md, 6.2, approved 30 November 2026). Any other name is
    /// refused – the files of the user are never deleted. Returns false when it could not be deleted.
    /// </summary>
    public static bool TryDeleteOwn(string path)
    {
        EnsureTemporary(path);
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates exactly one folder – never the folders above it: when the parent is missing, Windows refuses and nothing is
    /// created (the main folder on the server is never created, docs/rozbor_m3.md 7.2). Returns false when it was there.
    /// </summary>
    public static bool CreateSingleFolder(string path)
    {
        if (CreateDirectoryW(path, IntPtr.Zero))
            return true;

        var error = Marshal.GetLastPInvokeError();
        if (error == ErrorAlreadyExists && Directory.Exists(path))
            return false;

        throw new IOException($"{new Win32Exception(error).Message} {path}", unchecked((int)(0x80070000u | (uint)error)));
    }

    private static void EnsureTemporary(string path)
    {
        if (!TempFiles.IsTempFileName(Path.GetFileName(path)))
            throw new InvalidOperationException($"Only a temporary file of the application may be renamed or deleted: {path}");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string pathName, IntPtr securityAttributes);
}
