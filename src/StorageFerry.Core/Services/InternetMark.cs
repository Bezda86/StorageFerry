// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using System.Text;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The mark "file from the internet" (CLAUDE.md, rule 13; docs/rozbor_m4c.md, 4). Windows keeps it next to the content of a
/// file, in the stream Zone.Identifier: the number of the zone – 3 the internet, 4 restricted sites – and often the
/// address the file came from. Excel and Word open such a file in Protected View and block its macros. Every copy the
/// application makes gets the mark of its source, but only the number: the address has no business on the server. The
/// zones 0 to 2 (this computer, the local network, trusted sites) restrict nothing and are not copied; a mark without a
/// readable number counts as the internet.
/// </summary>
internal static class InternetMark
{
    public const int Internet = 3;
    public const int Restricted = 4;

    /// <summary>More of a mark is never read; it has tens of bytes, with long addresses hundreds.</summary>
    private const int MaxLength = 4096;

    // Errors of Windows when the disk or the server of the file keeps no such streams (FAT, exFAT, some NAS) …
    private const int ErrorInvalidFunction = 1;
    private const int ErrorNotSupported = 50;
    private const int ErrorInvalidParameter = 87;
    private const int ErrorInvalidName = 123;

    // … and when the mark is there, but another program holds it alone.
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;

    /// <summary>The path of the mark of the file.</summary>
    public static string PathOf(string file) => file + ":Zone.Identifier";

    /// <summary>What the application writes: the number of the zone and nothing else.</summary>
    public static byte[] ContentOf(int zone) =>
        Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"[ZoneTransfer]\r\nZoneId={zone}\r\n"));

    /// <summary>
    /// The zone of the file, 3 or 4, or null without a mark that restricts anything. Read with shared access (CLAUDE.md,
    /// rule 4) and closed at once: while the mark is open, a program that saves with ReplaceFile cannot save the file over
    /// the network. Any other error than a missing or an unsupported mark is thrown.
    /// </summary>
    public static int? ReadZone(string file) => ReadZone(file, FileOps.ReadAllBytesShared);

    /// <summary>The same with the read given by the caller, so the tests can simulate a disk that keeps no marks.</summary>
    internal static int? ReadZone(string file, Func<string, int, byte[]> read)
    {
        try
        {
            return ZoneIn(read(PathOf(file), MaxLength));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException
            || ErrorOf(ex) is ErrorInvalidFunction or ErrorNotSupported or ErrorInvalidParameter or ErrorInvalidName)
        {
            return null;
        }
        catch (IOException ex) when (ErrorOf(ex) is ErrorSharingViolation or ErrorLockViolation)
        {
            return Internet;
        }
    }

    private static int? ZoneIn(byte[] content)
    {
        foreach (var line in Encoding.Latin1.GetString(content).Split('\r', '\n'))
        {
            var parts = line.Split('=', 2);
            if (parts.Length != 2 || !string.Equals(parts[0].Trim(), "ZoneId", StringComparison.OrdinalIgnoreCase))
                continue;

            return int.TryParse(parts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var zone)
                ? zone switch { 0 or 1 or 2 => null, Restricted => Restricted, _ => Internet }
                : Internet;
        }

        return Internet;
    }

    private static int ErrorOf(IOException error) => error.HResult & 0xFFFF;
}

/// <summary>The mark of its source that a new copy gets too; the primitives of writing save it next to the content.</summary>
/// <param name="Zone">3 or 4 (<see cref="InternetMark"/>).</param>
/// <param name="Lost">Told the reason when the target cannot keep the mark; the copy goes on without it.</param>
/// <param name="BeforeWrite">The tests step in here, right before the mark is written; null in the application.</param>
internal sealed record CopiedMark(int Zone, Action<string> Lost, Action<string>? BeforeWrite);

/// <summary>
/// The marks "file from the internet" of the copies of one operation: the mark of each source, and – only in log.txt, once
/// per folder and operation – that a mark could not be read or that a target cannot keep it. Neither stops a copy.
/// </summary>
internal sealed class InternetMarks(IFreshReader reader, TimeSpan readTimeout, AppLog log, Action<OperationPoint, string>? checkpoint)
{
    private readonly HashSet<string> _reported = [];

    /// <summary>
    /// The mark the copy of this file gets, or null without one. To be asked before the content of the file is opened. A
    /// source that does not answer in time gives <see cref="TimeoutException"/>, as when its content is read.
    /// </summary>
    /// <param name="source">The file to be copied.</param>
    /// <param name="targetFolder">Where the copies go, for the log.</param>
    /// <param name="cancellationToken">Ends the operation.</param>
    public async Task<CopiedMark?> OfAsync(string source, string targetFolder, CancellationToken cancellationToken)
    {
        try
        {
            return await FileOps.WithTimeoutAsync(() => reader.ReadInternetZone(source), readTimeout, cancellationToken).ConfigureAwait(false) is { } zone
                ? new CopiedMark(
                    zone,
                    reason => Report(Strings.Log_InternetMarkLost, targetFolder, reason),
                    checkpoint is null ? null : path => checkpoint(OperationPoint.InternetMark, path))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report(Strings.Log_InternetMarkNotRead, ReachabilityCache.RootOf(source) ?? source, ex.Message);
            return null;
        }
    }

    private void Report(string format, string folder, string reason)
    {
        if (_reported.Add(format + folder))
            log.FileOnly(LogLevel.Warning, TextFormat.Format(format, folder, reason));
    }
}
