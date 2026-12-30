// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;

namespace StorageFerry.Tests.Core;

/// <summary>Name of a backup "XXX yyyy-MM-dd-HH-mm.ext" (docs/slozky.md, docs/rozbor_m1b.md 7.1).</summary>
public sealed class BackupNameTests
{
    /// <summary>A fixed zone, so the tests do not depend on the PC: SEČ (+1) and SELČ (+2).</summary>
    private static readonly TimeZoneInfo Prague = TimeZoneInfo.FindSystemTimeZoneById("Central Europe Standard Time");

    private static DateTime Utc(int year, int month, int day, int hour, int minute, int second = 0) =>
        new(year, month, day, hour, minute, second, DateTimeKind.Utc);

    [Fact]
    public void For_ExampleOfTheAssignment()
    {
        // Saved on 25. 11. 2026 at 16:50 local time (SEČ = UTC+1).
        Assert.Equal(
            "Seznam nářadí 2026-11-25-16-50.ods",
            BackupName.For("Seznam nářadí.ods", Utc(2026, 11, 25, 15, 50), Prague));
    }

    [Theory]
    [InlineData("Seznam.ods", "Seznam 2026-11-25-16-50.ods")]
    [InlineData("Evidence klíčů.xlsx", "Evidence klíčů 2026-11-25-16-50.xlsx")]
    [InlineData("Seznam - záznam změn.txt", "Seznam - záznam změn 2026-11-25-16-50.txt")]
    [InlineData("Štítky románů.lbx", "Štítky románů 2026-11-25-16-50.lbx")]
    [InlineData("Poznámky", "Poznámky 2026-11-25-16-50")]
    [InlineData("a.b.ods", "a.b 2026-11-25-16-50.ods")]
    public void For_AllExtensions(string fileName, string expected) =>
        Assert.Equal(expected, BackupName.For(fileName, Utc(2026, 11, 25, 15, 50), Prague));

    [Fact]
    public void For_CutsOffSeconds() =>
        Assert.Equal("Seznam 2026-11-25-16-50.ods", BackupName.For("Seznam.ods", Utc(2026, 11, 25, 15, 50, 59), Prague));

    [Fact]
    public void For_SummerTime() =>
        Assert.Equal("Seznam 2026-07-01-14-00.ods", BackupName.For("Seznam.ods", Utc(2026, 7, 1, 12, 0), Prague));

    [Fact]
    public void For_AutumnChange_TwoTimesGiveTheSameName()
    {
        // 25. 10. 2026: 02:30 SELČ (00:30 UTC) and an hour later 02:30 SEČ (01:30 UTC).
        var first = BackupName.For("Seznam.ods", Utc(2026, 10, 25, 0, 30), Prague);
        var second = BackupName.For("Seznam.ods", Utc(2026, 10, 25, 1, 30), Prague);

        Assert.Equal("Seznam 2026-10-25-02-30.ods", first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void For_SpringChange_SkipsTheMissingHour() =>
        Assert.Equal("Seznam 2026-03-29-03-00.ods", BackupName.For("Seznam.ods", Utc(2026, 3, 29, 1, 0), Prague));

    [Fact]
    public void For_NewYear_UsesLocalYear() =>
        Assert.Equal("Seznam 2027-01-01-00-30.ods", BackupName.For("Seznam.ods", Utc(2026, 12, 31, 23, 30), Prague));

    [Fact]
    public void For_LocalAndUnspecifiedTimesAreHandled()
    {
        var utc = Utc(2026, 11, 25, 15, 50);
        var expected = BackupName.For("Seznam.ods", utc, Prague);

        Assert.Equal(expected, BackupName.For("Seznam.ods", DateTime.SpecifyKind(utc, DateTimeKind.Unspecified), Prague));
        Assert.Equal(expected, BackupName.For("Seznam.ods", utc.ToLocalTime(), Prague));
    }

    [Theory]
    [InlineData("Seznam 2026-11-25-16-50.ods", 2, "Seznam 2026-11-25-16-50 (2).ods")]
    [InlineData("Seznam 2026-11-25-16-50.ods", 12, "Seznam 2026-11-25-16-50 (12).ods")]
    [InlineData("Poznámky 2026-11-25-16-50", 3, "Poznámky 2026-11-25-16-50 (3)")]
    public void WithNumber_PutsNumberBeforeExtension(string name, int number, string expected) =>
        Assert.Equal(expected, BackupName.WithNumber(name, number));

    [Fact]
    public void WithNumber_StartsWithTwo() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => BackupName.WithNumber("Seznam 2026-11-25-16-50.ods", 1));

    [Theory]
    [InlineData("Seznam nářadí 2026-11-25-16-50.ods", 1)]
    [InlineData("Seznam nářadí 2026-11-25-16-50 (2).ods", 2)]
    [InlineData("Seznam nářadí 2026-11-25-16-50 (15).ods", 15)]
    [InlineData("seznam NÁŘADÍ 2026-11-25-16-50.ODS", 1)]
    public void TryParse_RecognizesBackups(string candidate, int number)
    {
        Assert.True(BackupName.TryParse(candidate, "Seznam nářadí.ods", out var time, out var parsedNumber));
        Assert.Equal(new DateTime(2026, 11, 25, 16, 50, 0), time);
        Assert.Equal(number, parsedNumber);
    }

    [Theory]
    [InlineData("Seznam nářadí - záznam změn.txt")]
    [InlineData("Seznam nářadí - záznam změn 2026-11-25-16-50.txt")]
    [InlineData("Seznam nářadí - záznam změn 2026-11-25-16-50.ods")]
    [InlineData("Seznam nářadí 2026-11-25-16-50.xlsx")]
    [InlineData("Seznam nářadí 2026-11-25.ods")]
    [InlineData("Seznam nářadí 2026-13-25-16-50.ods")]
    [InlineData("Seznam nářadí 2026-11-25-24-50.ods")]
    [InlineData("Seznam nářadí 2026-11-25-16-50 (1).ods")]
    [InlineData("Seznam nářadí 2026-11-25-16-50 (02).ods")]
    [InlineData("Seznam nářadí 2026-11-25-16-50 (2)x.ods")]
    [InlineData("Seznam nářadí (1).ods")]
    [InlineData("Seznam nářadí.ods")]
    [InlineData("Kopie - Seznam nářadí 2026-11-25-16-50.ods")]
    [InlineData("Seznam nářadí 2026-11-25-16-50 (99999999999).ods")]
    [InlineData("")]
    public void TryParse_RejectsOtherNames(string candidate)
    {
        Assert.False(BackupName.TryParse(candidate, "Seznam nářadí.ods", out var time, out var number));
        Assert.Equal(default, time);
        Assert.Equal(1, number);
    }

    [Fact]
    public void TryParse_FileWithoutExtension()
    {
        Assert.True(BackupName.TryParse("Poznámky 2026-11-25-16-50 (2)", "Poznámky", out _, out var number));
        Assert.Equal(2, number);
        Assert.False(BackupName.TryParse("Poznámky 2026-11-25-16-50.txt", "Poznámky", out _, out _));
    }

    [Fact]
    public void TryParse_TheNameOfTheBackupItself()
    {
        var name = BackupName.For("Seznam.ods", Utc(2026, 11, 25, 15, 50), Prague);

        Assert.True(BackupName.TryParse(name, "Seznam.ods", out _, out _));
        Assert.True(BackupName.TryParse(BackupName.WithNumber(name, 2), "Seznam.ods", out _, out var number));
        Assert.Equal(2, number);
    }

    [Theory]
    [InlineData("Seznam 2026-11-25-16-50.ods", 2026)]
    [InlineData("Seznam 2026-11-25-16-50 (2).ods", 2026)]
    [InlineData("2025-10-15", 2025)]
    [InlineData("2024-01-31 (2)", 2024)]
    [InlineData("Ruční záloha 2023-05-01 opravená 2024-02-03.ods", 2024)]
    [InlineData("Seznam 2026-13-25-16-50.ods", null)]
    [InlineData("poznámky.txt", null)]
    [InlineData("2025", null)]
    [InlineData("Plán 2030-01-01.ods", null)]
    [InlineData("Plán 2025-03-01 až 2030-01-01.ods", 2025)]
    public void YearInName_LastValidDateNotLaterThanThisYear(string name, int? year) =>
        Assert.Equal(year, BackupName.YearInName(name, latestYear: 2026));
}
