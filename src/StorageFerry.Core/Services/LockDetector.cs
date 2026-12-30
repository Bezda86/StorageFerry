// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using System.Text;
using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>Lock file of a document found in its folder: the program and the name of the file.</summary>
public sealed record LockFile(LockApplication Application, string Name);

/// <summary>
/// Locks of documents (reference: LockDetector): LibreOffice (.~lock.name#) and Microsoft Office (~$name). The check
/// finds the lock files in the listing of the folder and reads them with shared access; nothing is ever written or deleted.
/// </summary>
public static class LockDetector
{
    /// <summary>A lock file is tiny (a line of LibreOffice, 165 bytes of Office); more is never read.</summary>
    public const int MaxLockFileLength = 64 * 1024;

    /// <summary>
    /// A longer name of the user or of the computer is shortened. Anyone who writes to the server can forge a lock, so
    /// both are also without control characters (docs/bezpecnost.md, finding 5).
    /// </summary>
    private const int MaxNameLength = 100;

    // Office writes the user name twice (checked with Excel of Microsoft 365, 30 November 2026): byte 0 is the length
    // of the name in the ANSI code page of the computer, bytes 1–54 the name padded with spaces, bytes 55–56 the length
    // in UTF-16 characters and from byte 57 the name in UTF-16, which keeps letters such as ř on any computer.
    private const int OfficeAnsiArea = 54;
    private const int OfficeUnicodeLengthOffset = 55;
    private const int OfficeUnicodeNameOffset = 57;

    /// <summary>Time of opening in a lock of LibreOffice.</summary>
    internal const string LibreOfficeTimeFormat = "dd.MM.yyyy HH:mm";

    static LockDetector()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Name of the lock of LibreOffice for the document: ".~lock.Seznam.ods#".</summary>
    public static string LibreOfficeLockName(string fileName) => ".~lock." + fileName + "#";

    /// <summary>
    /// Office creates the owner file "~$" + name; for longer names it replaces the first two characters (reference).
    /// </summary>
    internal static IEnumerable<string> OfficeOwnerFileNames(string fileName)
    {
        yield return "~$" + fileName;
        if (fileName.Length > 2)
            yield return "~$" + fileName[2..];
    }

    /// <summary>The name is a lock file of some document (of LibreOffice or of Office).</summary>
    public static bool IsLockFileName(string name) =>
        (name.StartsWith(".~lock.", StringComparison.Ordinal) && name.EndsWith('#'))
        || name.StartsWith("~$", StringComparison.Ordinal);

    /// <summary>The lock file of the document among the names of its folder (LibreOffice first, as in the reference), or null.</summary>
    public static LockFile? Find(string fileName, IEnumerable<string> namesInFolder)
    {
        ArgumentNullException.ThrowIfNull(namesInFolder);
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        var names = new HashSet<string>(namesInFolder, StringComparer.OrdinalIgnoreCase);
        var libreOffice = LibreOfficeLockName(fileName);
        if (names.TryGetValue(libreOffice, out var found))
            return new LockFile(LockApplication.LibreOffice, found);

        foreach (var owner in OfficeOwnerFileNames(fileName))
        {
            if (names.TryGetValue(owner, out found))
                return new LockFile(LockApplication.MicrosoftOffice, found);
        }

        return null;
    }

    /// <summary>
    /// Finds and reads the lock of the file next to it without a listing of the folder (File.Exists on each name of a
    /// lock). On a network path only off the thread of the window and with a time limit (CLAUDE.md, rule 6).
    /// </summary>
    public static LockInfo? Detect(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        var directory = Path.GetDirectoryName(filePath);
        var name = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(name))
            return null;

        var candidates = new[] { LibreOfficeLockName(name) }.Concat(OfficeOwnerFileNames(name));
        var existing = candidates.Where(candidate => File.Exists(Path.Combine(directory, candidate)));
        return Find(name, existing) is { } lockFile ? Read(Path.Combine(directory, lockFile.Name), lockFile.Application) : null;
    }

    /// <summary>
    /// Reads the found lock file with shared access. When it cannot be read (it is being written or has just been
    /// deleted), the lock still counts with an unknown user, as in the reference.
    /// </summary>
    public static LockInfo Read(string lockPath, LockApplication application)
    {
        DateTime fileTime;
        byte[]? content;
        try
        {
            fileTime = File.GetLastWriteTime(lockPath);
            content = FileOps.ReadAllBytesShared(lockPath, MaxLockFileLength);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            fileTime = DateTime.Now;
            content = null;
        }

        return Parse(application, lockPath, content, fileTime);
    }

    /// <summary>The lock from its content and the local time of the lock file (used when the content has no time).</summary>
    public static LockInfo Parse(LockApplication application, string lockPath, byte[]? content, DateTime fileTimeLocal) =>
        application == LockApplication.LibreOffice
            ? ParseLibreOffice(lockPath, content, fileTimeLocal)
            : ParseOffice(lockPath, content, fileTimeLocal);

    /// <summary>
    /// Lock of LibreOffice: the name from the settings of LibreOffice, the user of the system, the computer, the time
    /// of opening (dd.mm.yyyy hh:mm) and the profile, separated by commas, ended by a semicolon; commas and semicolons
    /// inside the values are escaped with a backslash.
    /// </summary>
    public static LockInfo ParseLibreOffice(string lockPath, byte[]? content, DateTime fileTimeLocal)
    {
        if (content is null)
            return new LockInfo(LockApplication.LibreOffice, null, null, fileTimeLocal, lockPath);

        var fields = SplitLockFields(DecodeUtf8(content));
        string? Field(int index) => index < fields.Count ? ForeignText.Clean(fields[index], MaxNameLength) : null;

        var since = DateTime.TryParseExact(Field(3), LibreOfficeTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var opened)
            ? opened
            : fileTimeLocal;
        return new LockInfo(LockApplication.LibreOffice, Field(0) ?? Field(1), Field(2), since, lockPath);
    }

    /// <summary>Owner file of Office: the user from its UTF-16 part, else from its ANSI part (Windows-1250 as the reference); no computer.</summary>
    public static LockInfo ParseOffice(string ownerPath, byte[]? content, DateTime fileTimeLocal) =>
        new(LockApplication.MicrosoftOffice, content is null ? null : ForeignText.Clean(OfficeUser(content), MaxNameLength), null, fileTimeLocal, ownerPath);

    internal static List<string> SplitLockFields(string content)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var escaped = false;

        foreach (var ch in content)
        {
            if (escaped)
            {
                current.Append(ch);
                escaped = false;
                continue;
            }

            switch (ch)
            {
                case '\\':
                    escaped = true;
                    break;
                case ',':
                    fields.Add(current.ToString());
                    current.Clear();
                    break;
                case ';':
                    fields.Add(current.ToString());
                    return fields;
                case '\r':
                case '\n':
                    break;
                default:
                    current.Append(ch);
                    break;
            }
        }

        fields.Add(current.ToString());
        return fields;
    }

    private static string DecodeUtf8(byte[] content)
    {
        var text = Encoding.UTF8.GetString(content);
        return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
    }

    private static string? OfficeUser(byte[] content)
    {
        if (content.Length > OfficeUnicodeNameOffset)
        {
            var length = BitConverter.ToUInt16(content, OfficeUnicodeLengthOffset);
            if (length is > 0 and <= OfficeAnsiArea && OfficeUnicodeNameOffset + (2 * length) <= content.Length)
            {
                var unicode = Encoding.Unicode.GetString(content, OfficeUnicodeNameOffset, 2 * length).Trim('\0', ' ');
                if (unicode.Length > 0 && !unicode.Any(char.IsControl))
                    return unicode;
            }
        }

        if (content.Length > 1)
        {
            int length = content[0];
            if (length > 0 && length < content.Length)
            {
                var ansi = DecodeAnsi(content.AsSpan(1, Math.Min(length, OfficeAnsiArea))).Trim('\0', ' ');
                if (ansi.Length > 0)
                    return ansi;
            }
        }

        return null;
    }

    private static string DecodeAnsi(ReadOnlySpan<byte> data)
    {
        try
        {
            return Encoding.GetEncoding(1250).GetString(data);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.Latin1.GetString(data);
        }
    }
}
