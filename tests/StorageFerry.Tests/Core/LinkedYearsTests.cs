// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The years in Archive that are links, asked before the window opens (docs/rozbor_m4b.md, 3.2): a backup older than the
/// newest year in Backup would go there. Only listings, no disk.
/// </summary>
public sealed class LinkedYearsTests
{
    private const string Archive = @"C:\PC\UKÁZKA 1\Archiv";

    private static readonly DateTime Now = InYear(2026);

    /// <summary>In the middle of the year, so the year is the same in every time zone.</summary>
    private static DateTime InYear(int year) => new(year, 6, 15, 10, 0, 0, DateTimeKind.Utc);

    private static FolderEntry Entry(string name, FileAttributes attributes) => new(name, 0, Now, attributes);

    private static LinkedYears Years(int? newestInBackup, params string[] links) => new(
        new FolderListing(Archive, [], links.Select(name => Entry(name, FileAttributes.Directory | FileAttributes.ReparsePoint)).Append(Entry("2020", FileAttributes.Directory))),
        new FolderListing(@"C:\PC\UKÁZKA 1\Záloha", newestInBackup is { } year ? [Entry($"Seznam {year}-06-15-12-00.ods", FileAttributes.Archive)] : []),
        Now);

    private static string? Ask(LinkedYears years, params int[] saved) => years.InTheWayOf(saved.Select(InYear))?[(Archive.Length + 1)..];

    [Theory]
    [InlineData("2025", FileAttributes.Directory | FileAttributes.ReparsePoint, true)]
    [InlineData("2025", FileAttributes.Directory, false)]
    [InlineData("rok 2025", FileAttributes.Directory | FileAttributes.ReparsePoint, false)]
    [InlineData("20255", FileAttributes.Directory | FileAttributes.ReparsePoint, false)]
    [InlineData("staré", FileAttributes.Directory | FileAttributes.ReparsePoint, false)]
    public void OnlyALinkNamedByAYear_Matters(string name, FileAttributes attributes, bool matters) =>
        Assert.Equal(matters, LinkedYears.IsYearLink(Entry(name, attributes)));

    [Fact]
    public void ABackupOlderThanTheNewestYear_GoesToItsYear()
    {
        Assert.Equal("2025", Ask(Years(2026, "2025", "2023"), 2025));
        Assert.Equal("2023", Ask(Years(2026, "2025", "2023"), 2026, 2023));
        Assert.Null(Ask(Years(2026, "2025", "2023"), 2024, 2026));
        Assert.Null(Ask(Years(2026, "2025"), 2020));
    }

    [Fact]
    public void ABackupOfTheNewestYear_StaysInBackup()
    {
        Assert.Null(Ask(Years(2025, "2025"), 2025));
        Assert.Null(Ask(Years(null, "2025"), 2025));
        Assert.Null(Ask(Years(2024, "2025"), 2025));
    }

    /// <summary>The backups of one file go to Backup one after another; the first one can bring a newer year.</summary>
    [Fact]
    public void TheOrderOfTheBackups_Decides()
    {
        Assert.Null(Ask(Years(null, "2025"), 2025, 2026));
        Assert.Equal("2025", Ask(Years(null, "2025"), 2026, 2025));
    }

    [Fact]
    public void TheNextFile_IsAskedWithTheBackupsOfTheFilesBefore()
    {
        var years = Years(null, "2025");

        Assert.Null(Ask(years, 2025, 2026));
        Assert.Equal("2025", Ask(years, 2025));
    }

    /// <summary>A refused file saves nothing, so it does not move the newest year.</summary>
    [Fact]
    public void ARefusedFile_DoesNotMatterForTheNextOne()
    {
        var years = Years(2024, "2025", "2023");

        Assert.Equal("2023", Ask(years, 2026, 2023));
        Assert.Null(Ask(years, 2025));
    }

    /// <summary>A wrong clock somewhere: such a backup counts as one from this year, as in the yearly move.</summary>
    [Fact]
    public void AYearThatHasNotCome_IsTheCurrentOne()
    {
        var years = Years(null, "2025", "2026");

        Assert.Null(Ask(years, 2031));
        Assert.Null(Ask(years, 2026));
        Assert.Equal("2025", Ask(years, 2025));
    }
}
