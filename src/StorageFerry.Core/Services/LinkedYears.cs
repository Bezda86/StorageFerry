// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The years in Archive of one group in whose place is a link, for the preparation of the windows of the download and the
/// upload (docs/rozbor_m4b.md, 3.2). A backup older than the newest year in Backup belongs to Archive\yyyy
/// (<see cref="YearlyArchive.Prepare"/>); when that folder is a link, the backup is refused (CLAUDE.md, rule 10) and the
/// file with it, so the window must not offer it. The files are asked in the order of the operation, each as if all files
/// before it were chosen: the newest year is then never lower than during the operation. It knows only the listings.
/// </summary>
internal sealed class LinkedYears
{
    private readonly Dictionary<int, string> _folders;
    private readonly int _currentYear;
    private int _newest;

    /// <param name="archive">Listing of the folder Archive of the group.</param>
    /// <param name="backup">Listing of its folder Backup.</param>
    /// <param name="nowUtc">Current time, for the tests (default: the clock of the PC, as for the backups).</param>
    public LinkedYears(FolderListing archive, FolderListing backup, DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(backup);

        var now = nowUtc ?? DateTime.UtcNow;
        _currentYear = now.ToLocalTime().Year;
        _newest = YearlyArchive.NewestYear(backup, nowUtc: now) ?? 0;
        _folders = archive.Subfolders.Where(IsYearLink)
            .ToDictionary(folder => int.Parse(folder.Name, CultureInfo.InvariantCulture), folder => Path.Combine(archive.Folder, folder.Name));
    }

    /// <summary>A link in place of a year ("2025"): nearly always there is none and nothing more is read.</summary>
    public static bool IsYearLink(FolderEntry folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return folder.IsLink && folder.Name.Length == 4 && folder.Name.All(char.IsAsciiDigit);
    }

    /// <summary>
    /// The year in Archive that is a link and where one of the backups of a file belongs, or null when all of them can be
    /// saved – the next file is then asked with them already in Backup.
    /// </summary>
    /// <param name="savedUtc">The last saves of the copies that go to Backup, in the order of the operation.</param>
    public string? InTheWayOf(IEnumerable<DateTime> savedUtc)
    {
        ArgumentNullException.ThrowIfNull(savedUtc);

        var newest = _newest;
        foreach (var year in savedUtc.Select(saved => saved.ToLocalTime().Year))
        {
            if (year < newest && _folders.TryGetValue(year, out var folder))
                return folder;
            newest = Math.Max(newest, Math.Min(year, _currentYear));
        }

        _newest = newest;
        return null;
    }
}
