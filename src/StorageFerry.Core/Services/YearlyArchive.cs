// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;

namespace StorageFerry.Core.Services;

/// <summary>An item moved from the folder Backup to Archive\yyyy.</summary>
public sealed record ArchiveMove(string From, string To);

/// <summary>An item that stayed in the folder Backup because it could not be moved (e.g. a file open in LibreOffice).</summary>
public sealed record ArchiveSkip(string Path, string Reason);

/// <summary>Result of <see cref="YearlyArchive.Prepare"/>.</summary>
/// <param name="NewestYear">The newest year N: items of older years were moved to the archive.</param>
/// <param name="TargetFolder">Folder for the new backup: Backup, or Archive\yyyy for a backup of an older year.</param>
/// <param name="Moved">Items moved to the archive.</param>
/// <param name="Skipped">Items that should have been moved but stayed, with the reason (the operation logs them as warnings).</param>
public sealed record YearlyArchiveResult(int NewestYear, string TargetFolder, IReadOnlyList<ArchiveMove> Moved, IReadOnlyList<ArchiveSkip> Skipped)
{
    /// <summary>
    /// Temporary files of the application older than <see cref="TempFiles.LeftoverAfter"/> in Backup – left by an
    /// interrupted operation; they stay where they are and the log reports them (docs/rozbor_m3.md, 6.2 C).
    /// </summary>
    public IReadOnlyList<string> LeftoverTemps { get; init; } = [];
}

/// <summary>
/// Yearly move from the folder Backup to Archive\yyyy (docs/slozky.md) on the PC and on the NAS, run before every new
/// backup. The folder Backup keeps only the newest year. Items are only moved – never deleted or overwritten (CLAUDE.md,
/// rules 3 and 5). On the server this is never called: the Backup on the server only grows.
/// </summary>
public static class YearlyArchive
{
    /// <summary>
    /// Moves the items of the folder Backup older than the newest year to Archive\year of the item and returns where the
    /// new backup belongs.
    /// <list type="bullet">
    /// <item>Items are the files and subfolders directly in Backup; a subfolder moves whole. Lock files of LibreOffice
    /// (.~lock.…#) and Office (~$…) and hidden or system files stay where they are.</item>
    /// <item>The year of an item is the last valid date yyyy-mm-dd in its name, otherwise the year of its last change
    /// (local time). A year later than the current year is not taken – a wrong clock somewhere must not empty Backup.</item>
    /// <item>The newest year N is the largest of the year of the new backup and the years of the items.</item>
    /// <item>A name that is taken in the archive gets " (2)", " (3)" …; an item that cannot be moved stays and is reported.</item>
    /// </list>
    /// The archive folders are created when something is moved; the target folder of the new backup is not created here.
    /// </summary>
    /// <param name="backupFolder">The folder Backup of the group on the PC or on the NAS.</param>
    /// <param name="archiveFolder">The folder Archive of the group on the PC or on the NAS.</param>
    /// <param name="newBackupYear">Year in the name of the new backup (local time of the last save of the file).</param>
    /// <param name="zone">Time zone of the dates of the last change (default: the zone of this PC).</param>
    /// <param name="nowUtc">Current time, for the tests (default: the clock of the PC).</param>
    /// <param name="checkYearFolder">
    /// Looks at the folder of a year in the archive before it is created and again before an item moves there, and throws an
    /// <see cref="IOException"/> when nothing may be written to it (a link, CLAUDE.md, rule 10); the item then stays in Backup.
    /// </param>
    public static YearlyArchiveResult Prepare(string backupFolder, string archiveFolder, int newBackupYear, TimeZoneInfo? zone = null, DateTime? nowUtc = null, Action<string>? checkYearFolder = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveFolder);

        zone ??= TimeZoneInfo.Local;
        var now = nowUtc ?? DateTime.UtcNow;
        var currentYear = TimeZoneInfo.ConvertTimeFromUtc(now, zone).Year;
        var items = Items(backupFolder, zone, currentYear);
        var leftovers = LeftoverTemps(backupFolder, now);

        var newest = Math.Min(newBackupYear, currentYear);
        foreach (var item in items)
            newest = Math.Max(newest, item.Year);

        var moved = new List<ArchiveMove>();
        var skipped = new List<ArchiveSkip>();
        foreach (var item in items.Where(item => item.Year < newest))
        {
            try
            {
                var yearFolder = Path.Combine(archiveFolder, YearText(item.Year));
                checkYearFolder?.Invoke(yearFolder);
                Directory.CreateDirectory(yearFolder);
                var target = FreePath(yearFolder, item.Info.Name, item.IsDirectory);

                checkYearFolder?.Invoke(yearFolder);
                if (item.IsDirectory)
                    Directory.Move(item.Info.FullName, target);
                else
                    File.Move(item.Info.FullName, target, overwrite: false);

                moved.Add(new ArchiveMove(item.Info.FullName, target));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Open in LibreOffice or Excel, or a folder with an open file: it stays and moves next time.
                skipped.Add(new ArchiveSkip(item.Info.FullName, ex.Message));
            }
        }

        var targetFolder = newBackupYear < newest ? Path.Combine(archiveFolder, YearText(newBackupYear)) : backupFolder;
        return new YearlyArchiveResult(newest, targetFolder, moved, skipped) { LeftoverTemps = leftovers };
    }

    /// <summary>
    /// The newest year of the items in a listing of the folder Backup, by the same rules as <see cref="Prepare"/>, or null
    /// when it has none: for the preparation of a window, which only reads (docs/rozbor_m4b.md, 3.2).
    /// </summary>
    internal static int? NewestYear(FolderListing backup, TimeZoneInfo? zone = null, DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(backup);

        zone ??= TimeZoneInfo.Local;
        var currentYear = TimeZoneInfo.ConvertTimeFromUtc(nowUtc ?? DateTime.UtcNow, zone).Year;
        return backup.Files.Select(file => YearOf(file, isDirectory: false, zone, currentYear))
            .Concat(backup.Subfolders.Select(folder => YearOf(folder, isDirectory: true, zone, currentYear)))
            .Max();
    }

    /// <summary>Temporary files of the application in Backup older than <see cref="TempFiles.LeftoverAfter"/>, sorted by name.</summary>
    private static List<string> LeftoverTemps(string backupFolder, DateTime nowUtc)
    {
        var folder = new DirectoryInfo(backupFolder);
        if (!folder.Exists)
            return [];

        return folder.EnumerateFiles()
            .Where(file => TempFiles.IsTempFileName(file.Name) && nowUtc - file.LastWriteTimeUtc > TempFiles.LeftoverAfter)
            .Select(file => file.Name)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Lock files of LibreOffice (.~lock.name#) and Microsoft Office (~$name) belong to an open document.</summary>
    internal static bool IsLockFile(string name) =>
        (name.StartsWith(".~lock.", StringComparison.Ordinal) && name.EndsWith('#'))
        || name.StartsWith("~$", StringComparison.Ordinal);

    private static List<Item> Items(string backupFolder, TimeZoneInfo zone, int currentYear)
    {
        var folder = new DirectoryInfo(backupFolder);
        if (!folder.Exists)
            return [];

        var items = new List<Item>();
        foreach (var info in folder.EnumerateFileSystemInfos())
        {
            var isDirectory = info is DirectoryInfo;
            if (YearOf(new FolderEntry(info.Name, 0, info.LastWriteTimeUtc, info.Attributes), isDirectory, zone, currentYear) is { } year)
                items.Add(new Item(info, isDirectory, year));
        }
        return items;
    }

    /// <summary>The year of an item of Backup; null for what stays there: locks of open documents, hidden and system items, temporary files of the application.</summary>
    private static int? YearOf(FolderEntry item, bool isDirectory, TimeZoneInfo zone, int currentYear)
    {
        if (item.IsHiddenOrSystem || IsLockFile(item.Name) || (!isDirectory && TempFiles.IsTempFileName(item.Name)))
            return null;

        return BackupName.YearInName(item.Name, currentYear)
            ?? Math.Min(TimeZoneInfo.ConvertTimeFromUtc(item.LastWriteTimeUtc, zone).Year, currentYear);
    }

    /// <summary>The name, or the first free one with " (2)", " (3)" …: before the extension for a file, at the end for a folder.</summary>
    private static string FreePath(string folder, string name, bool isDirectory)
    {
        for (var number = 1; ; number++)
        {
            var candidate = number == 1 ? name
                : isDirectory ? $"{name} ({number.ToString(CultureInfo.InvariantCulture)})"
                : BackupName.WithNumber(name, number);
            var path = Path.Combine(folder, candidate);
            if (!File.Exists(path) && !Directory.Exists(path))
                return path;
        }
    }

    private static string YearText(int year) => year.ToString(CultureInfo.InvariantCulture);

    private sealed record Item(FileSystemInfo Info, bool IsDirectory, int Year);
}
