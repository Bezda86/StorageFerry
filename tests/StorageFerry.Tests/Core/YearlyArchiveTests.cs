// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>Yearly move from Backup to Archive\yyyy (docs/slozky.md, docs/rozbor_m1b.md 7.3); nothing is deleted or overwritten.</summary>
public sealed class YearlyArchiveTests : IDisposable
{
    private static readonly TimeZoneInfo Prague = TimeZoneInfo.FindSystemTimeZoneById("Central Europe Standard Time");

    /// <summary>5. 1. 2027, as in the example of the analysis.</summary>
    private static readonly DateTime Now = new(2027, 1, 5, 8, 0, 0, DateTimeKind.Utc);

    private readonly TempWorkspace _ws = new();

    public YearlyArchiveTests()
    {
        Backup = Path.Combine(_ws.Pc, "UKÁZKA 1", "Záloha");
        Archive = Path.Combine(_ws.Pc, "UKÁZKA 1", "Archiv");
    }

    public void Dispose() => _ws.Dispose();

    private string Backup { get; }

    private string Archive { get; }

    [Fact]
    public void ExampleOfTheAnalysis()
    {
        var old = Write("Seznam nářadí 2026-12-30-10-15.ods", "prosinec");
        var folder = WriteFolder("2025-10-15", ("Seznam.ods", "ruční stažení"));
        var notes = Write("poznámky.txt", "poznámky", new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        var lockFile = Write(".~lock.Seznam nářadí 2026-12-30-10-15.ods#", "zámek");
        var current = Write("Seznam nářadí 2027-01-02-09-00.ods", "leden");

        var result = Prepare(2027);

        Assert.Equal(2027, result.NewestYear);
        Assert.Equal(Backup, result.TargetFolder);
        Assert.Empty(result.Skipped);
        Assert.True(File.Exists(Path.Combine(Archive, "2026", "Seznam nářadí 2026-12-30-10-15.ods")));
        Assert.Equal("ruční stažení", File.ReadAllText(Path.Combine(Archive, "2025", "2025-10-15", "Seznam.ods")));
        Assert.True(File.Exists(Path.Combine(Archive, "2026", "poznámky.txt")));
        Assert.False(File.Exists(old));
        Assert.False(Directory.Exists(folder));
        Assert.False(File.Exists(notes));
        Assert.True(File.Exists(lockFile));
        Assert.True(File.Exists(current));
        Assert.Equal(3, result.Moved.Count);
    }

    /// <summary>The preparation of the windows only reads, but takes the same newest year as the move (docs/rozbor_m4b.md, 3.2).</summary>
    [Fact]
    public void NewestYear_IsTheYearTheMoveTakes()
    {
        Assert.Null(NewestYear());
        Write(".~lock.Seznam 2027-01-02-09-00.ods#", "zámek", Now);
        var hidden = Write("skrytý 2027-01-02-09-00.ods", "skrytý", Now);
        File.SetAttributes(hidden, FileAttributes.Hidden);
        Write(TempFiles.NameFor("Seznam 2027-01-02-09-00.ods"), "dočasný", Now);
        Assert.Null(NewestYear());

        foreach (var (add, year) in new (Action Add, int Year)[]
                 {
                     (() => Write("Seznam 2023-06-01-10-00.ods", "podle názvu", Now), 2023),
                     (() => Write("bez data.txt", "podle změny", new DateTime(2024, 6, 1, 10, 0, 0, DateTimeKind.Utc)), 2024),
                     (() => WriteFolder("2025-10-15", ("Seznam.ods", "ruční stažení")), 2025),
                     (() => Write("Silvestr.txt", "v Praze už 2026", new DateTime(2025, 12, 31, 23, 30, 0, DateTimeKind.Utc)), 2026),
                     (() => Write("Seznam 2031-01-01-10-00.ods", "špatné hodiny", new DateTime(2031, 1, 1, 9, 0, 0, DateTimeKind.Utc)), 2027),
                 })
        {
            add();
            Assert.Equal(year, NewestYear());
        }

        Assert.Equal(2027, Prepare(2020).NewestYear);
    }

    private int? NewestYear() =>
        YearlyArchive.NewestYear(Directory.Exists(Backup) ? new FileSystemCheckReader().ListDirectory(Backup) : new FolderListing(Backup, []), Prague, Now);

    [Fact]
    public void SubfolderMovesWholeWithContentAndTimes()
    {
        var time = new DateTime(2025, 10, 15, 7, 30, 0, DateTimeKind.Utc);
        WriteFolder("2025-10-15", ("A.ods", "a"), ("vnořená\\B.txt", "b"));
        File.SetLastWriteTimeUtc(Path.Combine(Backup, "2025-10-15", "A.ods"), time);

        var result = Prepare(2027);

        var moved = Path.Combine(Archive, "2025", "2025-10-15");
        Assert.Equal(new ArchiveMove(Path.Combine(Backup, "2025-10-15"), moved), Assert.Single(result.Moved));
        Assert.Equal("a", File.ReadAllText(Path.Combine(moved, "A.ods")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(moved, "vnořená", "B.txt")));
        Assert.Equal(time, File.GetLastWriteTimeUtc(Path.Combine(moved, "A.ods")));
    }

    [Fact]
    public void YearFromTheDateOfLastChange_InLocalTime()
    {
        // 31. 12. 2026 23:30 UTC is already 1. 1. 2027 in Prague: the file belongs to 2027 and stays.
        var newYear = Write("bez data.txt", "x", new DateTime(2026, 12, 31, 23, 30, 0, DateTimeKind.Utc));
        var oldYear = Write("starý.txt", "y", new DateTime(2026, 12, 31, 22, 30, 0, DateTimeKind.Utc));

        var result = Prepare(2027);

        Assert.True(File.Exists(newYear));
        Assert.Equal(Path.Combine(Archive, "2026", "starý.txt"), Assert.Single(result.Moved).To);
        Assert.False(File.Exists(oldYear));
    }

    [Fact]
    public void YearInNameWinsOverDateOfLastChange()
    {
        var file = Write("Seznam 2025-03-01-10-00.ods", "x", new DateTime(2027, 1, 4, 10, 0, 0, DateTimeKind.Utc));

        var result = Prepare(2027);

        Assert.Equal(Path.Combine(Archive, "2025", "Seznam 2025-03-01-10-00.ods"), Assert.Single(result.Moved).To);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void BackupOfOlderYear_GoesStraightToArchive()
    {
        // Synchronization to the NAS copies a backup from last year while the NAS already has this year.
        var current = Write("Seznam 2027-01-02-09-00.ods", "leden");

        var result = Prepare(2026);

        Assert.Equal(2027, result.NewestYear);
        Assert.Equal(Path.Combine(Archive, "2026"), result.TargetFolder);
        Assert.Empty(result.Moved);
        Assert.True(File.Exists(current));
    }

    [Fact]
    public void ItemsOfTheNewestYear_Stay()
    {
        var a = Write("Seznam 2027-01-02-09-00.ods", "a");
        var b = Write("Seznam 2027-01-04-09-00.ods", "b");

        var result = Prepare(2027);

        Assert.Empty(result.Moved);
        Assert.Equal(Backup, result.TargetFolder);
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(b));
    }

    [Fact]
    public void NewerItemThanTheNewBackup_MovesOlderOnes()
    {
        // The new backup is from 2026, but Backup has an item of 2027: N = 2027.
        Write("Seznam 2027-01-02-09-00.ods", "leden");
        var older = Write("Seznam 2026-11-02-09-00.ods", "listopad");

        var result = Prepare(2026);

        Assert.Equal(2027, result.NewestYear);
        Assert.False(File.Exists(older));
        Assert.Equal(Path.Combine(Archive, "2026"), result.TargetFolder);
    }

    [Fact]
    public void TakenNames_GetNumbers()
    {
        TempWorkspace.WriteFile(Path.Combine(Archive, "2026", "poznámky.txt"), "dřívější");
        Directory.CreateDirectory(Path.Combine(Archive, "2025", "2025-10-15"));
        Write("poznámky.txt", "nové", new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        WriteFolder("2025-10-15", ("Seznam.ods", "x"));

        Prepare(2027);

        Assert.Equal("dřívější", File.ReadAllText(Path.Combine(Archive, "2026", "poznámky.txt")));
        Assert.Equal("nové", File.ReadAllText(Path.Combine(Archive, "2026", "poznámky (2).txt")));
        Assert.True(File.Exists(Path.Combine(Archive, "2025", "2025-10-15 (2)", "Seznam.ods")));
    }

    [Fact]
    public void LockedFile_StaysWithReasonAndMovesNextTime()
    {
        var locked = Write("Seznam 2026-12-30-10-15.ods", "otevřený");
        var other = Write("Seznam 2026-12-29-10-15.ods", "zavřený");

        YearlyArchiveResult result;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            result = Prepare(2027);

        var skipped = Assert.Single(result.Skipped);
        Assert.Equal(locked, skipped.Path);
        Assert.False(string.IsNullOrWhiteSpace(skipped.Reason));
        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(other));

        var next = Prepare(2027);

        Assert.Empty(next.Skipped);
        Assert.False(File.Exists(locked));
        Assert.Equal("otevřený", File.ReadAllText(Path.Combine(Archive, "2026", "Seznam 2026-12-30-10-15.ods")));
    }

    [Fact]
    public void LockFilesAndHiddenOrSystemFiles_Stay()
    {
        var old = new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var libreOffice = Write(".~lock.Seznam 2025-06-01-10-00.ods#", "zámek", old);
        var office = Write("~$eznam 2025-06-01-10-00.xlsx", "zámek", old);
        var hidden = Write("desktop.ini", "x", old);
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        var thumbs = Write("Thumbs.db", "x", old);
        File.SetAttributes(thumbs, FileAttributes.Hidden);

        var result = Prepare(2027);

        Assert.Empty(result.Moved);
        Assert.Empty(result.Skipped);
        Assert.All(new[] { libreOffice, office, hidden, thumbs }, path => Assert.True(File.Exists(path)));
    }

    [Fact]
    public void NothingIsDeletedOrOverwritten()
    {
        Write("Seznam 2025-06-01-10-00.ods", "a");
        Write("Seznam 2026-06-01-10-00.ods", "b");
        Write("Seznam 2027-01-02-10-00.ods", "c");
        WriteFolder("2024-05-05", ("X.ods", "d"), ("Y.ods", "e"));
        TempWorkspace.WriteFile(Path.Combine(Archive, "2026", "Seznam 2026-06-01-10-00.ods"), "jiný obsah");
        var before = Contents();

        Prepare(2027);

        Assert.Equal(before, Contents());
    }

    [Fact]
    public void MissingBackupFolder_MovesNothingAndTargetIsBackup()
    {
        var result = Prepare(2027);

        Assert.Equal(2027, result.NewestYear);
        Assert.Equal(Backup, result.TargetFolder);
        Assert.Empty(result.Moved);
        Assert.False(Directory.Exists(Backup));
        Assert.False(Directory.Exists(Archive));
    }

    [Fact]
    public void MissingArchive_IsCreatedWhenSomethingMoves()
    {
        Write("Seznam 2026-12-30-10-15.ods", "x");

        Prepare(2027);

        Assert.True(File.Exists(Path.Combine(Archive, "2026", "Seznam 2026-12-30-10-15.ods")));
    }

    [Fact]
    public void SecondRun_MovesNothingMore()
    {
        Write("Seznam 2026-12-30-10-15.ods", "x");
        Write("Seznam 2027-01-02-10-00.ods", "y");
        Prepare(2027);

        var second = Prepare(2027);

        Assert.Empty(second.Moved);
        Assert.Empty(second.Skipped);
    }

    [Fact]
    public void FutureDatesDoNotEmptyTheBackup()
    {
        // A file from a PC with a wrong clock (2030 in its name and its time) must not push this year to the archive.
        var future = Write("Plán 2030-01-01.ods", "x", new DateTime(2030, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        var current = Write("Seznam 2027-01-02-10-00.ods", "y");

        var result = Prepare(2030);

        Assert.Equal(2027, result.NewestYear);
        Assert.Equal(Backup, result.TargetFolder);
        Assert.Empty(result.Moved);
        Assert.True(File.Exists(future));
        Assert.True(File.Exists(current));
    }

    /// <summary>
    /// The folder of the year is looked at before it is created and again before the move – it may have become a link in the
    /// meantime (CLAUDE.md, rule 10). Whenever the look refuses it, the item stays with the reason; nothing is moved.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedYear_KeepsTheItemInBackup(bool onlyAfterItWasCreated)
    {
        var old = Write("Seznam 2026-12-30-10-15.ods", "prosinec");
        var yearFolder = Path.Combine(Archive, "2026");

        var result = YearlyArchive.Prepare(Backup, Archive, 2027, Prague, Now, folder =>
        {
            Assert.Equal(yearFolder, folder);
            if (!onlyAfterItWasCreated || Directory.Exists(folder))
                throw new IOException("je odkaz");
        });

        Assert.Empty(result.Moved);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal((old, "je odkaz"), (skipped.Path, skipped.Reason));
        Assert.Equal("prosinec", File.ReadAllText(old));
        Assert.Equal(onlyAfterItWasCreated, Directory.Exists(yearFolder));
    }

    private YearlyArchiveResult Prepare(int newBackupYear) => YearlyArchive.Prepare(Backup, Archive, newBackupYear, Prague, Now);

    private string Write(string name, string content, DateTime? lastWriteUtc = null)
    {
        var path = Path.Combine(Backup, name);
        TempWorkspace.WriteFile(path, content, lastWriteUtc ?? new DateTime(2027, 1, 4, 10, 0, 0, DateTimeKind.Utc));
        return path;
    }

    private string WriteFolder(string name, params (string Path, string Content)[] files)
    {
        var folder = Path.Combine(Backup, name);
        Directory.CreateDirectory(folder);
        foreach (var (path, content) in files)
            TempWorkspace.WriteFile(Path.Combine(folder, path), content);
        return folder;
    }

    /// <summary>Contents of all files under the folder of the group, sorted – the same set before and after means nothing was lost.</summary>
    private List<string> Contents() =>
        Directory.GetFiles(Path.Combine(_ws.Pc, "UKÁZKA 1"), "*", SearchOption.AllDirectories)
            .Select(File.ReadAllText)
            .Order(StringComparer.Ordinal)
            .ToList();
}
