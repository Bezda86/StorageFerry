// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using System.Text.RegularExpressions;

namespace StorageFerry.Core.Services;

/// <summary>
/// Name of a backup of a managed file in the folder Backup (docs/slozky.md): the name of the file, a space, the local
/// time of its last save as yyyy-MM-dd-HH-mm and the extension – "Seznam nářadí 2026-11-25-16-50.ods".
/// A backup with the same name but another content gets " (2)", " (3)" … before the extension (<see cref="BackupTarget"/>).
/// </summary>
public static partial class BackupName
{
    /// <summary>Format of the time in the name; seconds are cut off.</summary>
    public const string TimeFormat = "yyyy-MM-dd-HH-mm";

    /// <summary>
    /// Name of the backup of the file saved at the given time. The time is the last save of the file (its
    /// LastWriteTimeUtc), converted to the local time of the given zone (default: the zone of this PC).
    /// </summary>
    public static string For(string fileName, DateTime lastWriteUtc, TimeZoneInfo? zone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return At(fileName, TimeZoneInfo.ConvertTimeFromUtc(AsUtc(lastWriteUtc), zone ?? TimeZoneInfo.Local));
    }

    /// <summary>Name of the backup with the given local time of the last save – for the copy of an existing backup (<see cref="TryParse"/>).</summary>
    public static string At(string fileName, DateTime savedLocal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var (stem, extension) = Split(fileName);
        return $"{stem} {savedLocal.ToString(TimeFormat, CultureInfo.InvariantCulture)}{extension}";
    }

    /// <summary>The name with " (n)" before the extension: "… 2026-11-25-16-50 (2).ods"; n is at least 2.</summary>
    public static string WithNumber(string backupName, int number)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupName);
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 2);

        var (stem, extension) = Split(backupName);
        return $"{stem} ({number.ToString(CultureInfo.InvariantCulture)}){extension}";
    }

    /// <summary>
    /// Recognizes a backup of the file only by the whole pattern "name time[ (n)].extension", case insensitive as
    /// in Windows. The time must be a valid date and time and n at least 2. Copies such as "Name (1).ods" or names
    /// that only begin with the name of the file are not backups.
    /// </summary>
    public static bool TryParse(string candidate, string fileName, out DateTime localTime, out int number)
    {
        localTime = default;
        number = 1;
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrWhiteSpace(fileName))
            return false;

        var (stem, extension) = Split(fileName);
        var prefix = stem + " ";
        if (candidate.Length < prefix.Length + TimeFormat.Length + extension.Length
            || !candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !candidate.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            return false;

        var middle = candidate[prefix.Length..^extension.Length];
        if (middle.Length < TimeFormat.Length
            || !DateTime.TryParseExact(middle[..TimeFormat.Length], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out localTime))
            return false;

        var rest = middle[TimeFormat.Length..];
        if (rest.Length == 0)
            return true;

        var match = NumberSuffix().Match(rest);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out number))
        {
            localTime = default;
            number = 1;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Year of the last valid date yyyy-mm-dd in the name that is not later than the given year (the current year by
    /// the clock of the PC), or null when the name has none. It finds the year of a backup ("… 2026-11-25-16-50.ods")
    /// and of an older subfolder ("2025-10-15").
    /// </summary>
    public static int? YearInName(string name, int latestYear)
    {
        int? year = null;
        foreach (Match match in DateInName().Matches(name ?? string.Empty))
        {
            if (DateTime.TryParseExact(match.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && date.Year <= latestYear)
                year = date.Year;
        }
        return year;
    }

    private static (string Stem, string Extension) Split(string fileName) =>
        (Path.GetFileNameWithoutExtension(fileName), Path.GetExtension(fileName));

    private static DateTime AsUtc(DateTime time) => time.Kind switch
    {
        DateTimeKind.Local => time.ToUniversalTime(),
        DateTimeKind.Unspecified => DateTime.SpecifyKind(time, DateTimeKind.Utc),
        _ => time,
    };

    /// <summary>" (n)" with n of at least 2 and without leading zeros.</summary>
    [GeneratedRegex(@"^ \(([2-9]|[1-9][0-9]+)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberSuffix();

    [GeneratedRegex(@"(?<![0-9])[0-9]{4}-[0-9]{2}-[0-9]{2}(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex DateInName();
}
