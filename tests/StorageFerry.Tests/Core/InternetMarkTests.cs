// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using System.Text;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The mark "file from the internet" of Windows (CLAUDE.md, rule 13; docs/rozbor_m4c.md, 4 and 7): every copy the
/// application makes has the zone of its source and never the address, with the content and the time untouched; a target
/// that cannot keep it does not stop the copy, and the check never reads it. All in a TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class InternetMarkTests
{
    /// <summary>All the application writes: the number of the zone.</summary>
    private const string Internet = "[ZoneTransfer]\r\nZoneId=3\r\n";
    private const string Restricted = "[ZoneTransfer]\r\nZoneId=4\r\n";

    private const string NoMarksHere = "značky tu nejsou";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Format(string text, params object?[] values) => TextFormat.Format(text, values);

    private static DateTime Recently => DateTime.UtcNow.AddMinutes(-5);

    // ------------------------------------------------------------------ Reading

    [Theory]
    [InlineData("[ZoneTransfer]\r\nZoneId=3\r\n", 3)]
    [InlineData("[ZoneTransfer]\r\nZoneId=4", 4)]
    [InlineData("[zonetransfer]\nzoneid = 4 \nHostUrl=https://example.com/a.xlsx", 4)]
    [InlineData("[ZoneTransfer]\r\nZoneId=0\r\n", null)]
    [InlineData("[ZoneTransfer]\r\nZoneId=1\r\n", null)]
    [InlineData("[ZoneTransfer]\r\nZoneId=2\r\n", null)]
    [InlineData("", 3)]
    [InlineData("[ZoneTransfer]\r\n", 3)]
    [InlineData("[ZoneTransfer]\r\nZoneId=\r\n", 3)]
    [InlineData("[ZoneTransfer]\r\nZoneId=x\r\n", 3)]
    [InlineData("[ZoneTransfer]\r\nZoneId=-1\r\n", 3)]
    [InlineData("[ZoneTransfer]\r\nZoneId=1000\r\n", 3)]
    [InlineData("HostUrl=https://example.com/?ZoneId=0\r\n", 3)]
    public void Read_GivesTheZone_ANumberThatCannotBeReadIsTheInternet(string content, int? zone)
    {
        using var ws = new TempWorkspace();
        var path = MarkedFile(ws, Encoding.UTF8.GetBytes(content));

        Assert.Equal(zone, InternetMark.ReadZone(path));
    }

    [Fact]
    public void Read_AMarkInUtf16_IsTheInternet()
    {
        using var ws = new TempWorkspace();
        var path = MarkedFile(ws, Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("[ZoneTransfer]\r\nZoneId=0\r\n")).ToArray());

        Assert.Equal(3, InternetMark.ReadZone(path));
    }

    /// <summary>At most 4 kB of the mark is read: the zone at its start is known, behind a long address it is not.</summary>
    [Fact]
    public void Read_ALargeMark_OnlyItsStart()
    {
        using var ws = new TempWorkspace();
        var address = "HostUrl=https://example.com/" + new string('a', 5000) + "\r\n";

        Assert.Equal(4, InternetMark.ReadZone(MarkedFile(ws, Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=4\r\n" + address))));
        Assert.Equal(3, InternetMark.ReadZone(MarkedFile(ws, Encoding.ASCII.GetBytes("[ZoneTransfer]\r\n" + address + "ZoneId=0\r\n"))));
    }

    [Fact]
    public void Read_WithoutAMark_IsNull()
    {
        using var ws = new TempWorkspace();
        var path = Path.Combine(ws.Pc, "bez značky.xlsx");
        TempWorkspace.WriteFile(path, "obsah");

        Assert.Null(InternetMark.ReadZone(path));
        Assert.Null(InternetMark.ReadZone(Path.Combine(ws.Pc, "chybí.xlsx")));
        Assert.Null(InternetMark.ReadZone(Path.Combine(ws.Pc, "chybí", "a.xlsx")));
    }

    /// <summary>A program that writes the mark is not disturbed (CLAUDE.md, rule 4); one that holds it alone hides only the number.</summary>
    [Fact]
    public void Read_WhileAnotherProgramHasItOpen()
    {
        using var ws = new TempWorkspace();
        var path = MarkedFile(ws, Encoding.ASCII.GetBytes(Restricted));

        using (new FileStream(path + ":Zone.Identifier", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            Assert.Equal(4, InternetMark.ReadZone(path));
        using (new FileStream(path + ":Zone.Identifier", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(3, InternetMark.ReadZone(path));
    }

    /// <summary>What a disk or a server without such streams answers means no mark, a mark held by another program is the internet.</summary>
    [Theory]
    [InlineData(1, null)]
    [InlineData(50, null)]
    [InlineData(87, null)]
    [InlineData(123, null)]
    [InlineData(32, 3)]
    [InlineData(33, 3)]
    public void Read_WhereTheMarkCannotBeOpened(int error, int? zone) =>
        Assert.Equal(zone, InternetMark.ReadZone("Ceník.xlsx", (_, _) => throw WindowsError(error)));

    [Fact]
    public void Read_AnotherErrorIsNotHidden()
    {
        Assert.Throws<IOException>(() => InternetMark.ReadZone("Ceník.xlsx", (_, _) => throw WindowsError(59)));
        Assert.Throws<UnauthorizedAccessException>(() => InternetMark.ReadZone("Ceník.xlsx", (_, _) => throw new UnauthorizedAccessException()));
    }

    /// <summary>Such an error does not stop the copy, the content can be read: log.txt says it once per disk and operation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMarkThatCannotBeRead_DoesNotStopTheCopy(bool denied)
    {
        using var fx = new FolderFixture();
        var log = fx.UseLogFile();
        foreach (var name in new[] { "a.jpg", @"Sklep\b.jpg" })
            TempWorkspace.MarkFromInternet(fx.OnServer(name, name));
        var service = fx.OperationService(freshReader: new Marks { OnRead = _ => throw (denied ? new UnauthorizedAccessException("chyba čtení") : new IOException("chyba čtení")) });

        var summary = await fx.DownloadAsync(service);

        Assert.Equal((2, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        AssertCopy(fx.ServerFile("a.jpg"), fx.PcFile("a.jpg"), mark: null);
        var expected = Format(Strings.Log_InternetMarkNotRead, ReachabilityCache.RootOf(fx.ServerFolder), "chyba čtení");
        Assert.Equal(1, Count(File.ReadAllText(log), expected));
        Assert.DoesNotContain(expected, fx.Messages);
    }

    // ------------------------------------------------------------------ The copies (4.1)

    /// <summary>The temporary file: its content, SHA-256, size and time are the same as without the mark, and the address is not there.</summary>
    [Fact]
    public async Task Write_SavesOnlyTheZone_AndTheTimeStays()
    {
        using var ws = new TempWorkspace();
        var path = Path.Combine(ws.Pc, TempFiles.NameFor("Ceník.xlsx"));
        var time = new DateTime(2026, 11, 30, 13, 20, 41, DateTimeKind.Utc);
        var lost = new List<string>();
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("obsah souboru"));
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The mark is a stream of NTFS.");

        var written = await FileWriting.WriteNewAsync(source, path, time, new CopiedMark(4, lost.Add, null), TimeSpan.FromSeconds(5), log: null, Token);

        Assert.Equal(Restricted, TempWorkspace.MarkOf(path));
        Assert.Equal("obsah souboru", File.ReadAllText(path));
        Assert.Equal(FileOps.ComputeHash(path), written.Hash);
        Assert.Equal((written.Length, time), (new FileInfo(path).Length, File.GetLastWriteTimeUtc(path)));
        Assert.Empty(lost);
    }

    [Fact]
    public async Task Download_GivesEveryCopyTheMarkOfTheFileOnTheServer()
    {
        using var fx = new OperationFixture("Ceník.xlsx", "Seznam.ods");
        fx.Downloaded("Seznam.ods");
        TempWorkspace.MarkFromInternet(fx.WorkingFile("Seznam.ods"));
        TempWorkspace.WriteFile(fx.ServerFile("Seznam.ods"), "nová verze", Recently);
        TempWorkspace.MarkFromInternet(fx.ServerFile("Ceník.xlsx"));
        var saved = File.GetLastWriteTimeUtc(fx.ServerFile("Ceník.xlsx"));

        var summary = await fx.DownloadAsync();

        Assert.Equal((2, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        var backup = Assert.Single(Directory.GetFiles(fx.BackupFolder, "Ceník*"));
        foreach (var copy in new[] { fx.CurrentFile("Ceník.xlsx"), fx.WorkingFile("Ceník.xlsx"), backup })
            AssertCopy(fx.ServerFile("Ceník.xlsx"), copy, Internet, saved);

        // The version from the server has no mark, so its copies have none – not even over a copy that had one.
        foreach (var copy in Directory.GetFiles(fx.BackupFolder, "Seznam*").Append(fx.CurrentFile("Seznam.ods")).Append(fx.WorkingFile("Seznam.ods")))
            Assert.Null(TempWorkspace.MarkOf(copy));
        Assert.Empty(fx.TempFilesLeft());
    }

    /// <summary>The new version has the mark of the working copy, the backup on the server the mark of the version it saves.</summary>
    [Theory]
    [InlineData(3, 4)]
    [InlineData(null, 3)]
    [InlineData(3, null)]
    public async Task Upload_GivesEveryCopyTheMarkOfItsSource(int? onPc, int? onServer)
    {
        using var fx = new OperationFixture("Ceník.xlsx");
        fx.Downloaded("Ceník.xlsx");
        TempWorkspace.WriteFile(fx.WorkingFile("Ceník.xlsx"), "moje úprava", Recently);
        Mark(fx.WorkingFile("Ceník.xlsx"), onPc);
        Mark(fx.ServerFile("Ceník.xlsx"), onServer);
        var previous = FileOps.ComputeHash(fx.ServerFile("Ceník.xlsx"));
        var previousSaved = File.GetLastWriteTimeUtc(fx.ServerFile("Ceník.xlsx"));

        var summary = await fx.UploadAsync();

        Assert.Equal((1, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        var saved = File.GetLastWriteTimeUtc(fx.WorkingFile("Ceník.xlsx"));
        var backupOnPc = Assert.Single(Directory.GetFiles(fx.BackupFolder));
        foreach (var copy in new[] { fx.ServerFile("Ceník.xlsx"), fx.CurrentFile("Ceník.xlsx"), backupOnPc })
            AssertCopy(fx.WorkingFile("Ceník.xlsx"), copy, Written(onPc), saved);
        var backupOnServer = Assert.Single(Directory.GetFiles(fx.ServerBackupFolder));
        Assert.Equal((previous, previousSaved, Written(onServer)), (FileOps.ComputeHash(backupOnServer), File.GetLastWriteTimeUtc(backupOnServer), TempWorkspace.MarkOf(backupOnServer)));
        Assert.Empty(fx.TempFilesLeft());
    }

    /// <summary>A copy on the PC that goes to Backup before it is overwritten keeps its own mark.</summary>
    [Fact]
    public async Task Download_OverAChangedWorkingCopy_BacksItUpWithItsMark()
    {
        using var fx = new OperationFixture("Ceník.xlsx");
        fx.Downloaded("Ceník.xlsx");
        TempWorkspace.WriteFile(fx.WorkingFile("Ceník.xlsx"), "moje úprava", Recently);
        TempWorkspace.MarkFromInternet(fx.WorkingFile("Ceník.xlsx"), zone: 4);
        TempWorkspace.WriteFile(fx.ServerFile("Ceník.xlsx"), "nová verze", Recently.AddMinutes(1));

        await fx.DownloadAsync(names: "Ceník.xlsx");

        Assert.Null(TempWorkspace.MarkOf(fx.WorkingFile("Ceník.xlsx")));
        var backup = Assert.Single(Directory.GetFiles(fx.BackupFolder), path => File.ReadAllText(path) == "moje úprava");
        Assert.Equal(Restricted, TempWorkspace.MarkOf(backup));
    }

    [Fact]
    public async Task DownloadOfAManagedFolder_CopiesTheMark()
    {
        using var fx = new FolderFixture();
        fx.Synced("změněný.jpg", "stará verze");
        fx.Synced("smazaný.jpg", "vrátit");
        File.Delete(fx.PcFile("smazaný.jpg"));
        fx.OnServer("změněný.jpg", "nová verze", Recently);
        fx.OnServer(@"Sklep\nový.jpg", "nový");
        fx.OnServer("bez značky.jpg", "bez značky");
        var marked = new[] { "změněný.jpg", "smazaný.jpg", @"Sklep\nový.jpg" };
        foreach (var name in marked)
            TempWorkspace.MarkFromInternet(fx.ServerFile(name));

        var summary = await fx.DownloadAsync(choose: _ => true);

        Assert.Equal((4, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        foreach (var name in marked)
            AssertCopy(fx.ServerFile(name), fx.PcFile(name), Internet);
        Assert.Null(TempWorkspace.MarkOf(fx.PcFile("bez značky.jpg")));

        // Nothing to do afterwards: the mark changed neither the time nor the content.
        Assert.Equal(ManagedFolderState.Unchanged, (await fx.CheckAsync()).State);
    }

    [Fact]
    public async Task UploadOfAManagedFolder_CopiesTheMark()
    {
        using var fx = new FolderFixture();
        fx.Synced("změněný.jpg", "stará verze");
        fx.Synced("odznačený.jpg", "stará verze");
        TempWorkspace.MarkFromInternet(fx.ServerFile("odznačený.jpg"));
        fx.OnPc("změněný.jpg", "nová verze", Recently);
        fx.OnPc("odznačený.jpg", "nová verze", Recently);
        fx.OnPc(@"Sklep\nový.jpg", "nový");
        TempWorkspace.MarkFromInternet(fx.PcFile("změněný.jpg"));
        TempWorkspace.MarkFromInternet(fx.PcFile(@"Sklep\nový.jpg"), zone: 4);

        var summary = await fx.UploadAsync();

        Assert.Equal((3, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        AssertCopy(fx.PcFile("změněný.jpg"), fx.ServerFile("změněný.jpg"), Internet);
        AssertCopy(fx.PcFile(@"Sklep\nový.jpg"), fx.ServerFile(@"Sklep\nový.jpg"), Restricted);
        AssertCopy(fx.PcFile("odznačený.jpg"), fx.ServerFile("odznačený.jpg"), mark: null);
        Assert.Equal(ManagedFolderState.Unchanged, (await fx.CheckAsync()).State);
    }

    [Fact]
    public async Task SyncToTheNas_CopiesTheMark()
    {
        using var fx = new NasFixture("Ceník.xlsx");
        var folder = fx.AddFolder();
        fx.Synced("Working", "Ceník.xlsx", "stará verze");
        fx.OnNas(@"Working\Ceník.xlsx", "změnil někdo jiný", NasFixture.Later);
        TempWorkspace.MarkFromInternet(fx.Nas("Working", "Ceník.xlsx"), zone: 4);
        fx.OnPc(@"Working\Ceník.xlsx", "moje úprava", NasFixture.Later);
        fx.OnPc(@"Current\Ceník.xlsx", "stažená verze");
        fx.OnPc(@"Backup\Ceník 2026-12-01-08-00.xlsx", "záloha");
        fx.SyncedInFolder(folder, "Román A1.jpg", "stará verze");
        fx.OnPc(@"Originals\Román A1.jpg", "nová verze", NasFixture.Later);
        fx.OnPc(@"Originals\Sklep\Román B1.jpg", "nový");
        var copies = new[] { @"Working\Ceník.xlsx", @"Current\Ceník.xlsx", @"Backup\Ceník 2026-12-01-08-00.xlsx", @"Originals\Román A1.jpg", @"Originals\Sklep\Román B1.jpg" };
        foreach (var copy in copies)
            TempWorkspace.MarkFromInternet(fx.Pc(copy));

        var result = await fx.SyncAsync();

        Assert.Equal((NasSyncOutcome.Finished, 0), (result.Outcome, fx.State.Nas.NotCopied));
        foreach (var copy in copies)
            AssertCopy(fx.Pc(copy), fx.Nas(copy), Internet);
        var kept = Assert.Single(Directory.GetFiles(fx.Nas("Backup")), path => File.ReadAllText(path) == "změnil někdo jiný");
        Assert.Equal(Restricted, TempWorkspace.MarkOf(kept));

        // The state is of the copies with their marks: nothing is copied again.
        fx.Entries.Clear();
        await fx.SyncAsync(NasSyncTrigger.Automatic);
        Assert.Empty(fx.TakeLog());
        foreach (var copy in copies)
            Assert.Equal(Internet, TempWorkspace.MarkOf(fx.Nas(copy)));
    }

    // ------------------------------------------------------------------ A target that cannot keep the mark

    /// <summary>The copies are made without the mark, log.txt says it once per folder and operation and the window not at all.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATargetWithoutMarks_GetsTheCopiesWithoutThem(bool denied)
    {
        using var fx = new FolderFixture();
        var log = fx.UseLogFile();
        var names = new[] { "a.jpg", "b.jpg", @"Sklep\c.jpg" };
        foreach (var name in names)
            TempWorkspace.MarkFromInternet(fx.OnServer(name, name));
        fx.OnPoint = (point, path) =>
        {
            if (denied && point == OperationPoint.InternetMark)
                throw new UnauthorizedAccessException(NoMarksHere);
            FailToMark(point, path);
        };
        var service = fx.OperationService();

        var summary = await fx.DownloadAsync(service);

        Assert.Equal((3, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        foreach (var name in names)
            AssertCopy(fx.ServerFile(name), fx.PcFile(name), mark: null);
        var lost = Format(Strings.Log_InternetMarkLost, fx.PcFolder, NoMarksHere);
        Assert.Equal((1, 1), (Count(File.ReadAllText(log), lost), Count(File.ReadAllText(log), NoMarksHere)));
        Assert.DoesNotContain(lost, fx.Messages);

        // Another operation says it again.
        TempWorkspace.MarkFromInternet(fx.OnServer("d.jpg", "d"));
        await fx.DownloadAsync(service);
        Assert.Equal(2, Count(File.ReadAllText(log), lost));
    }

    /// <summary>The managed files have a writer each and a temporary folder in common: still once per folder.</summary>
    [Fact]
    public async Task ATargetWithoutMarks_IsReportedOnce_ForAllManagedFiles()
    {
        using var fx = new OperationFixture("Ceník.xlsx", "Sazby.xlsx");
        var log = fx.UseLogFile();
        TempWorkspace.MarkFromInternet(fx.ServerFile("Ceník.xlsx"));
        TempWorkspace.MarkFromInternet(fx.ServerFile("Sazby.xlsx"));
        fx.OnPoint = (point, path) =>
        {
            if (!path.StartsWith(fx.LocalTempFolder, StringComparison.OrdinalIgnoreCase))
                FailToMark(point, path);
        };

        var summary = await fx.DownloadAsync();

        Assert.Equal((2, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Null(TempWorkspace.MarkOf(fx.WorkingFile("Sazby.xlsx")));
        Assert.Equal(1, Count(File.ReadAllText(log), Format(Strings.Log_InternetMarkLost, fx.Group.PcRoot, NoMarksHere)));

        // The upload: the backups of the previous versions and the new ones go to the main folder, the other copies to the PC.
        foreach (var name in new[] { "Ceník.xlsx", "Sazby.xlsx" })
        {
            TempWorkspace.WriteFile(fx.WorkingFile(name), "moje úprava", Recently);
            TempWorkspace.MarkFromInternet(fx.WorkingFile(name));
        }
        Assert.Equal(2, (await fx.UploadAsync()).Done);
        Assert.Equal(1, Count(File.ReadAllText(log), Format(Strings.Log_InternetMarkLost, fx.Group.ServerRoot, NoMarksHere)));
        Assert.Equal(2, Count(File.ReadAllText(log), Format(Strings.Log_InternetMarkLost, fx.Group.PcRoot, NoMarksHere)));
        Assert.Null(TempWorkspace.MarkOf(fx.ServerFile("Ceník.xlsx")));
    }

    [Fact]
    public async Task ANasWithoutMarks_GetsTheCopiesWithoutThem()
    {
        using var fx = new NasFixture("Ceník.xlsx");
        fx.AddFolder();
        var copies = new[] { @"Working\Ceník.xlsx", @"Originals\Román A1.jpg", @"Originals\Román B1.jpg" };
        foreach (var copy in copies)
        {
            fx.OnPc(copy, copy);
            TempWorkspace.MarkFromInternet(fx.Pc(copy));
        }
        fx.OnPoint = FailToMark;

        await fx.SyncAsync();

        Assert.Equal(0, fx.State.Nas.NotCopied);
        foreach (var copy in copies)
            AssertCopy(fx.Pc(copy), fx.Nas(copy), mark: null);
        Assert.Equal(1, Count(File.ReadAllText(fx.LogPath), Format(Strings.Log_InternetMarkLost, fx.Group.NasRoot, NoMarksHere)));
    }

    /// <summary>A target that stops answering while the mark is written is no target without marks: the copy is not finished.</summary>
    [Fact]
    public async Task ATargetThatDoesNotAnswer_IsAnErrorOfTheCopy()
    {
        using var fx = new FolderFixture();
        fx.Synced("a.jpg", "stará verze");
        TempWorkspace.MarkFromInternet(fx.OnServer("a.jpg", "nová verze", Recently));
        fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.InternetMark)
                throw new NoProgressException(path, TimeSpan.FromSeconds(5));
        };

        var summary = await fx.DownloadAsync();

        Assert.Equal((0, 0, 1), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal("stará verze", File.ReadAllText(fx.PcFile("a.jpg")));
        Assert.Empty(fx.TempFilesLeft());
    }

    /// <summary>A source that stops answering is an error of the copy, as when its content is read: the mark is not left out silently.</summary>
    [Fact]
    public async Task ASourceThatDoesNotAnswer_IsNotCopied()
    {
        using var fx = new FolderFixture();
        fx.OnServer("a.jpg", "a");
        using var release = new ManualResetEventSlim();
        var service = Impatient(fx, new Marks { OnRead = _ => release.Wait(TimeSpan.FromSeconds(30), Token) });

        var summary = await fx.DownloadAsync(service);
        release.Set();

        Assert.Equal((0, 0, 1), (summary.Done, summary.Skipped, summary.Failed));
        Assert.False(File.Exists(fx.PcFile("a.jpg")));
        Assert.Empty(fx.TempFilesLeft());
    }

    /// <summary>
    /// While the mark is open, a program that saves with ReplaceFile cannot save the file over the network (4.1): when the
    /// copy is written, the application no longer has the mark of the source open.
    /// </summary>
    [Fact]
    public async Task TheMarkOfTheSource_IsClosedBeforeTheContentIsCopied()
    {
        using var fx = new FolderFixture();
        var source = fx.OnServer("a.jpg", "a");
        TempWorkspace.MarkFromInternet(source);
        var free = false;
        fx.OnPoint = (point, _) =>
        {
            if (point != OperationPoint.InternetMark)
                return;
            using (new FileStream(source + ":Zone.Identifier", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                free = true;
        };

        await fx.DownloadAsync();

        Assert.True(free);
        Assert.Equal(Internet, TempWorkspace.MarkOf(fx.PcFile("a.jpg")));
    }

    // ------------------------------------------------------------------ The check and the window of the upload

    /// <summary>The check, the window of the download and the comparison with the NAS never ask for the mark: they would open every file.</summary>
    [Fact]
    public async Task TheChecks_NeverReadTheMark()
    {
        var marks = new Marks();
        using var fx = new OperationFixture("Ceník.xlsx", "Seznam.ods");
        fx.Downloaded("Ceník.xlsx");
        TempWorkspace.WriteFile(fx.WorkingFile("Ceník.xlsx"), "moje úprava", Recently);
        var service = fx.Service(marks);
        await service.CheckAsync(fx.Items, fx.State, cancellationToken: Token);
        await service.PlanDownloadAsync(fx.Items, fx.State, cancellationToken: Token);

        using var folders = new FolderFixture();
        folders.Synced("a.jpg", "a");
        folders.OnPc("a.jpg", "upravený", Recently);
        folders.OnServer("nový.jpg", "nový");
        var folderService = folders.OperationService(freshReader: marks);
        await folders.CheckAsync(folderService);
        await folders.CheckLocalAsync(folderService);
        await folders.PlanDownloadAsync(folderService);

        using var nas = new NasFixture("Ceník.xlsx");
        nas.OnPc(@"Working\Ceník.xlsx", "verze");
        await nas.CompareAsync(nas.Service(freshReader: marks));

        Assert.Empty(marks.Read);
    }

    /// <summary>The window of the upload shows everything that goes to the server (CLAUDE.md, rule 1), so also the mark.</summary>
    [Fact]
    public async Task TheWindowOfTheUpload_ShowsTheMarkOfAManagedFile()
    {
        using var fx = new OperationFixture("Ceník.xlsx", "Seznam.ods", "Beze změny.ods", "Nový.xlsx");
        File.Delete(fx.ServerFile("Nový.xlsx"));
        foreach (var name in new[] { "Ceník.xlsx", "Seznam.ods", "Beze změny.ods" })
            fx.Downloaded(name);
        TempWorkspace.WriteFile(fx.WorkingFile("Ceník.xlsx"), "moje úprava", Recently);
        TempWorkspace.WriteFile(fx.WorkingFile("Seznam.ods"), "moje úprava", Recently);
        TempWorkspace.WriteFile(fx.WorkingFile("Nový.xlsx"), "nový", Recently);
        TempWorkspace.MarkFromInternet(fx.WorkingFile("Ceník.xlsx"));
        TempWorkspace.MarkFromInternet(fx.WorkingFile("Nový.xlsx"));
        TempWorkspace.MarkFromInternet(fx.WorkingFile("Beze změny.ods"));
        var marks = new Marks();

        var plan = await fx.Service(marks).PrepareUploadAsync(fx.Items, fx.State, cancellationToken: Token);

        var lines = plan.Items.ToDictionary(item => item.Item.FileName, item => item.Lines);
        Assert.Equal(Strings.Upload_Item_FromInternet, lines["Ceník.xlsx"][2]);
        Assert.Equal(Strings.Upload_Item_FromInternet, lines["Nový.xlsx"][1]);
        Assert.DoesNotContain(Strings.Upload_Item_FromInternet, lines["Seznam.ods"]);
        Assert.Equal(
            new[] { "Ceník.xlsx", "Nový.xlsx", "Seznam.ods" }.Select(fx.WorkingFile).Order(StringComparer.Ordinal),
            marks.Read.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheWindowOfTheUpload_ShowsTheMarkOfAFileOfAManagedFolder()
    {
        using var fx = new FolderFixture();
        fx.Synced("změněný.jpg", "stará verze");
        fx.Synced("beze změny.jpg", "stejný");
        fx.OnPc("změněný.jpg", "nová verze", Recently);
        fx.OnPc("nový.jpg", "nový");
        fx.OnPc("bez značky.jpg", "nový");
        fx.OnPc("nastroj.exe", "text");
        foreach (var name in new[] { "změněný.jpg", "nový.jpg", "beze změny.jpg", "nastroj.exe" })
            TempWorkspace.MarkFromInternet(fx.PcFile(name));
        var marks = new Marks();

        var folder = await fx.PlanUploadAsync(fx.OperationService(freshReader: marks));

        var notes = folder!.Files.ToDictionary(file => file.RelativePath, file => file.Note);
        var saved = Format(Strings.Upload_Folder_SavedOnPc, TextFormat.Format("{0:g}", File.GetLastWriteTimeUtc(fx.PcFile("změněný.jpg")).ToLocalTime()));
        Assert.Equal(saved + "; " + Strings.Upload_FromInternet, notes["změněný.jpg"]);
        Assert.Equal(Strings.Upload_FromInternet, notes["nový.jpg"]);
        Assert.Null(notes["bez značky.jpg"]);
        Assert.Null(notes["nastroj.exe"]);
        Assert.Equal(new[] { "bez značky.jpg", "nový.jpg", "změněný.jpg" }.Select(fx.PcFile).Order(StringComparer.Ordinal), marks.Read.Order(StringComparer.Ordinal));
    }

    /// <summary>The window opens without the notes when the marks cannot be read; a disk that does not answer is asked only once.</summary>
    [Fact]
    public async Task TheWindowOfTheUpload_DoesNotWaitForEveryMark()
    {
        using var fx = new FolderFixture();
        for (var number = 1; number <= 5; number++)
            TempWorkspace.MarkFromInternet(fx.OnPc($"foto {number}.jpg", "nový"));

        var broken = new Marks { OnRead = _ => throw new IOException("chyba čtení") };
        var folder = await fx.PlanUploadAsync(fx.OperationService(freshReader: broken));
        Assert.Equal(5, broken.Read.Count);
        Assert.All(folder!.Files, file => Assert.Equal((null, null), (file.Note, file.Blocked)));

        using var release = new ManualResetEventSlim();
        var silent = new Marks { OnRead = _ => release.Wait(TimeSpan.FromSeconds(30), Token) };
        folder = await fx.PlanUploadAsync(Impatient(fx, silent));
        release.Set();
        Assert.Single(silent.Read);
        Assert.Equal(5, folder!.Count(FolderUploadAction.New));
    }

    // ------------------------------------------------------------------ Helpers

    private static IOException WindowsError(int error) => new("chyba Windows", unchecked((int)(0x80070000u | (uint)error)));

    private static string MarkedFile(TempWorkspace ws, byte[] mark)
    {
        var path = Path.Combine(ws.Pc, "Ceník.xlsx");
        TempWorkspace.WriteFile(path, "obsah");
        TempWorkspace.WriteMark(path, mark);
        return path;
    }

    private static void Mark(string path, int? zone)
    {
        if (zone is { } number)
            TempWorkspace.MarkFromInternet(path, number);
    }

    private static string? Written(int? zone) => zone switch { 3 => Internet, 4 => Restricted, _ => null };

    /// <summary>The copy has this mark and nothing else of the source changed on the way: neither the content nor the time.</summary>
    private static void AssertCopy(string source, string copy, string? mark, DateTime? savedUtc = null)
    {
        Assert.Equal(mark, TempWorkspace.MarkOf(copy));
        Assert.Equal(FileOps.ComputeHash(source), FileOps.ComputeHash(copy));
        Assert.Equal(savedUtc ?? File.GetLastWriteTimeUtc(source), File.GetLastWriteTimeUtc(copy));
    }

    /// <summary>What a disk without such streams does.</summary>
    private static void FailToMark(OperationPoint point, string path)
    {
        if (point == OperationPoint.InternetMark)
            throw new IOException(NoMarksHere);
    }

    /// <summary>A service that waits for one read only shortly.</summary>
    private static ServerSyncService Impatient(FolderFixture fx, IFreshReader freshReader) => new()
    {
        FreshReader = freshReader,
        Processes = new FakeProcessList(),
        ReadTimeout = TimeSpan.FromMilliseconds(300),
        FinalCheckGap = TimeSpan.Zero,
        LocalTempFolder = Path.Combine(fx.Ws.Root, "localtemp"),
    };

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    /// <summary>The real fresh reads with the files whose mark was read; <see cref="OnRead"/> stands for a disk that fails or does not answer.</summary>
    private sealed class Marks : IFreshReader
    {
        private readonly FileSystemFreshReader _disk = new();

        public ConcurrentQueue<string> Read { get; } = new();

        public Action<string>? OnRead { get; init; }

        public FileFacts ReadFacts(string path) => _disk.ReadFacts(path);

        public FoundLock? FindLock(string filePath) => _disk.FindLock(filePath);

        public FileAttributes? ReadFolderAttributes(string folder) => _disk.ReadFolderAttributes(folder);

        public int? ReadInternetZone(string path)
        {
            Read.Enqueue(path);
            OnRead?.Invoke(path);
            return _disk.ReadInternetZone(path);
        }
    }
}
