// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The comparison of the PC with the NAS (docs/rozbor_m4.md, 3.1, steps 1–4): what it decides for the managed files, the
/// backups and the managed folders, when it reads the content, what a NAS that is off or stops answering means, and that
/// it writes nothing.
/// </summary>
public sealed class NasCompareTests : IDisposable
{
    private const string Stav = "Stav sklepu.ods";
    private const string Vydej = "Měsíční přehled 2026-11.ods";
    private readonly NasFixture _fx = new(Stav, Vydej);

    public void Dispose() => _fx.Dispose();

    private static string Format(string text, params object?[] arguments) => TextFormat.Format(text, arguments);

    private static string NotCopied(string name, string part, string reason) => Format(Strings.Log_NasNotCopied, name, part, reason);

    private static string Local(DateTime utc) => utc.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);

    private async Task<NasGroupPlan> CompareGroupAsync(NasSyncService? service = null) => Assert.Single((await _fx.CompareAsync(service)).Groups);

    private async Task<NasFilePlan> CompareStavAsync() => (await CompareGroupAsync()).Files.Single(file => file.FileName == Stav);

    private static (FolderKind, NasDecision)[] Copies(NasFilePlan file) => file.Copies.Select(copy => (copy.Kind, copy.Decision)).ToArray();

    // ------------------------------------------------------------------ Managed files

    [Fact]
    public async Task FirstSync_BothCopiesAreNew_WorkingFirst()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPc(@"Current\Stav sklepu.ods", "1.7");

        var file = await CompareStavAsync();

        Assert.Equal(new[] { (FolderKind.Working, NasDecision.New), (FolderKind.Current, NasDecision.New) }, Copies(file));
        Assert.Equal((_fx.Pc("Working", Stav), _fx.Nas("Working", Stav)), (file.Copies[0].Source, file.Copies[0].Target));
        Assert.True(file.HasWork);
        Assert.Empty(file.Problems);
        Assert.Empty(_fx.Hashed);
    }

    [Fact]
    public async Task TheSameWithState_IsNothingToDo()
    {
        _fx.Synced("Working", Stav, "1.8");
        _fx.Synced("Current", Stav, "1.7");

        var plan = await _fx.CompareAsync();

        Assert.False(plan.HasWork);
        Assert.Empty(plan.Groups[0].Files[0].Copies);
        Assert.Empty(_fx.Hashed);
    }

    [Fact]
    public async Task TheSameWithoutState_IsOnlyAdopted()
    {
        _fx.OnBoth(@"Working\Stav sklepu.ods", "1.8");

        var plan = await _fx.CompareAsync();

        Assert.Equal(new[] { (FolderKind.Working, NasDecision.Adopt) }, Copies(plan.Groups[0].Files[0]));
        Assert.False(plan.HasWork);
        Assert.Empty(_fx.Hashed);
    }

    [Fact]
    public async Task ChangedOnPc_IsOverwritten_WithoutReadingTheContent()
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);

        Assert.Equal(new[] { (FolderKind.Working, NasDecision.Overwrite) }, Copies(await CompareStavAsync()));
        Assert.Empty(_fx.Hashed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherSizeOnNas_IsChangedElsewhere_AndKeepsWhetherItWasSynced(bool synced)
    {
        _fx.OnBoth(@"Working\Stav sklepu.ods", "1.7");
        if (synced)
            _fx.RecordFile("Working", Stav);
        _fx.OnNas(@"Working\Stav sklepu.ods", "práce z notebooku", NasFixture.Later);

        var copy = Assert.Single((await CompareStavAsync()).Copies);

        Assert.Equal(NasDecision.ChangedElsewhere, copy.Decision);
        Assert.Equal(synced, copy.HasState);
        Assert.Equal(NasFixture.Later, copy.Nas.LastWriteTimeUtc);
        Assert.Empty(_fx.Hashed);
    }

    /// <summary>The same size but another time: the content decides – the same as on the PC or as at the last sync, or another one.</summary>
    [Theory]
    [InlineData("abc", "abc", "abc", NasDecision.SameContent)]
    [InlineData("xyz", "abc", "abc", NasDecision.SameContent)]
    [InlineData("xyz", "nas", "abc", NasDecision.ChangedElsewhere)]
    public async Task TheSameSize_IsDecidedByTheContent(string pc, string nas, string synced, NasDecision expected)
    {
        _fx.Synced("Working", Stav, synced);
        _fx.OnPc(@"Working\Stav sklepu.ods", pc, NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", nas, NasFixture.Later.AddHours(1));

        Assert.Equal(new[] { (FolderKind.Working, expected) }, Copies(await CompareStavAsync()));
        Assert.Equal(new[] { _fx.Nas("Working", Stav), _fx.Pc("Working", Stav) }, _fx.Hashed);
    }

    /// <summary>The content is read only where it can decide; a copy of another size than on the PC is compared with the state only.</summary>
    [Fact]
    public async Task TheContentOnPc_IsReadOnlyWithTheSameSize()
    {
        _fx.Synced("Working", Stav, "abc");
        _fx.OnPc(@"Working\Stav sklepu.ods", "delší obsah", NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", "abc", NasFixture.Later);

        Assert.Equal(new[] { (FolderKind.Working, NasDecision.SameContent) }, Copies(await CompareStavAsync()));
        Assert.Equal(new[] { _fx.Nas("Working", Stav) }, _fx.Hashed);
    }

    [Fact]
    public async Task MissingOnPc_StaysOnNas_AndTheFolderIsNamed()
    {
        _fx.Synced("Working", Stav, "1.8");
        _fx.Synced("Current", Stav, "1.8");
        File.Delete(_fx.Pc("Working", Stav));

        var file = await CompareStavAsync();

        Assert.Equal(new[] { "Working" }, file.MissingOnPc);
        Assert.Empty(file.Copies);
        Assert.False(file.HasWork);
    }

    [Fact]
    public async Task BeforeTheFirstDownload_NothingIsCopied()
    {
        _fx.OnNas(@"Working\Stav sklepu.ods", "z přechodného režimu");

        var group = await CompareGroupAsync();

        Assert.False(group.HasWork);
        Assert.Equal(new[] { "Working" }, group.Files[0].MissingOnPc);
        Assert.Empty(group.Files[1].MissingOnPc);
        Assert.Empty(group.Problems);
    }

    /// <summary>A copy open on another computer is skipped with the name of its lock; the content of the lock is not read.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LockedOnNas_IsSkipped(bool office)
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        var lockPath = office
            ? TempWorkspace.CreateOfficeOwnerFile(_fx.Nas("Working", Stav), "Karel")
            : TempWorkspace.CreateLibreOfficeLock(_fx.Nas("Working", Stav), "Karel", "NOTEBOOK");
        using var reader = new HangingCheckReader();

        var file = (await CompareGroupAsync(_fx.Service(reader))).Files[0];

        Assert.Empty(file.Copies);
        Assert.Equal(new NasProblem(LogLevel.Warning, NotCopied("Stav sklepu", "Working", Format(Strings.Reason_NasCopyLocked, Path.GetFileName(lockPath)))), Assert.Single(file.Problems));
        Assert.Empty(reader.Locks);
        Assert.Empty(_fx.Hashed);
    }

    /// <summary>The lock matters only for a copy that would be overwritten: the same copy is adopted, a missing one is new.</summary>
    [Fact]
    public async Task LockedOnNas_ButNothingToOverwrite_IsNoProblem()
    {
        _fx.OnBoth(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPc(@"Current\Stav sklepu.ods", "1.8");
        TempWorkspace.CreateLibreOfficeLock(_fx.Nas("Working", Stav), "Karel", "NOTEBOOK");

        var file = await CompareStavAsync();

        Assert.Empty(file.Problems);
        Assert.Equal(new[] { (FolderKind.Working, NasDecision.Adopt), (FolderKind.Current, NasDecision.New) }, Copies(file));
    }

    /// <summary>A document open on the PC does not matter: its last saved version is copied.</summary>
    [Fact]
    public async Task LockedOnPc_IsCopied()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        TempWorkspace.CreateLibreOfficeLock(_fx.Pc("Working", Stav), "Karel", "PC");

        Assert.Equal(new[] { (FolderKind.Working, NasDecision.New) }, Copies(await CompareStavAsync()));
    }

    [Fact]
    public async Task InactiveFiles_AreNotCompared()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.File(Stav).IsActive = false;

        var group = await CompareGroupAsync();

        Assert.Equal(new[] { Vydej }, group.Files.Select(file => file.FileName));
        Assert.False(group.HasWork);
    }

    [Fact]
    public async Task ACopyThatCannotBeRead_IsAProblem_TheOthersGoOn()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "abc", NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", "xyz");
        _fx.OnPc(@"Working\Měsíční přehled 2026-11.ods", "přehled");
        _fx.OnPoint = (_, path) =>
        {
            if (path == _fx.Nas("Working", Stav))
                throw new IOException("chyba disku NAS");
        };

        var group = await CompareGroupAsync();

        Assert.Equal(new NasProblem(LogLevel.Error, NotCopied("Stav sklepu", "Working", "chyba disku NAS")), Assert.Single(group.Files[0].Problems));
        Assert.Equal(new[] { (FolderKind.Working, NasDecision.New) }, Copies(group.Files[1]));
    }

    // ------------------------------------------------------------------ Backups (5.4)

    [Fact]
    public async Task MissingBackups_AreFoundInBackupAndArchive()
    {
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30 (2).ods", "1.7 jinak");
        _fx.OnPc(@"Archive\2025\Stav sklepu 2025-11-03-08-15.ods", "1.2", new DateTime(2025, 11, 3, 7, 15, 0, DateTimeKind.Utc));

        var backups = (await CompareStavAsync()).Backups;

        Assert.Equal(
            new[]
            {
                (_fx.Pc("Archive", "2025", "Stav sklepu 2025-11-03-08-15.ods"), "Stav sklepu 2025-11-03-08-15.ods"),
                (_fx.Pc("Backup", "Stav sklepu 2026-12-12-10-30.ods"), "Stav sklepu 2026-12-12-10-30.ods"),
                (_fx.Pc("Backup", "Stav sklepu 2026-12-12-10-30 (2).ods"), "Stav sklepu 2026-12-12-10-30.ods"),
            },
            backups.Select(backup => (backup.Source, backup.Name)));
        Assert.Equal(new DateTime(2025, 11, 3, 8, 15, 0), backups[0].SavedLocal);
    }

    /// <summary>Only whole names of backups of the active files; other files, subfolders and folders that are no year stay on the PC.</summary>
    [Fact]
    public async Task OtherFilesOfTheBackup_AreNotCopied()
    {
        _fx.OnPc(@"Backup\Stav sklepu (1).ods", "kopie");
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30 kopie.ods", "kopie");
        _fx.OnPc(@"Backup\Poznámky.txt", "text");
        _fx.OnPc(@"Backup\2025-10-15\Stav sklepu 2025-10-15-10-00.ods", "podsložka");
        _fx.OnPc(@"Archive\Staré\Stav sklepu 2024-10-15-10-00.ods", "není rok");
        _fx.OnPc(@"Archive\Stav sklepu 2024-10-15-10-00.ods", "mimo složku roku");

        var group = await CompareGroupAsync();

        Assert.All(group.Files, file => Assert.Empty(file.Backups));
        Assert.False(group.HasWork);
    }

    [Theory]
    [InlineData(@"Backup\Stav sklepu 2026-12-12-10-30.ods")]
    [InlineData(@"Backup\Stav sklepu 2026-12-12-10-30 (3).ods")]
    [InlineData(@"Archive\2026\Stav sklepu 2026-12-12-10-30.ods")]
    public async Task ABackupThatIsThere_IsNotMissing_WhateverItsNumberAndFolder(string onNas)
    {
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");
        _fx.OnNas(onNas, "1.7");

        Assert.Empty((await CompareStavAsync()).Backups);
        Assert.Empty(_fx.Hashed);
    }

    [Theory]
    [InlineData("1.7", 0)]
    [InlineData("9.9", 1)]
    public async Task ABackupWithAnotherTimeOfTheLastChange_IsComparedByTheContent(string onNas, int missing)
    {
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");
        _fx.OnNas(@"Backup\Stav sklepu 2026-12-12-10-30.ods", onNas, NasFixture.Later);

        Assert.Equal(missing, (await CompareStavAsync()).Backups.Count);
        Assert.Equal(2, _fx.Hashed.Count);
    }

    [Fact]
    public async Task ABackupOfAnotherSize_IsMissing_WithoutReadingTheContent()
    {
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");
        _fx.OnNas(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "jiný obsah");

        Assert.Single((await CompareStavAsync()).Backups);
        Assert.Empty(_fx.Hashed);
    }

    // ------------------------------------------------------------------ Managed folders (6.1)

    [Fact]
    public async Task ManagedFolder_EachRowOfTheTable()
    {
        var pictures = _fx.AddFolder();
        _fx.OnPc(@"Originals\Sklep 2027\Nový.jpg", "nový");
        _fx.OnBoth(@"Originals\Převzatý.jpg", "stejný");
        _fx.SyncedInFolder(pictures, "Beze změny.jpg", "stejný");
        _fx.SyncedInFolder(pictures, "Změněný.jpg", "v1");
        _fx.OnPc(@"Originals\Změněný.jpg", "v2 z PC", NasFixture.Later);
        _fx.SyncedInFolder(pictures, "Jiný čas.jpg", "obsah");
        _fx.OnNas(@"Originals\Jiný čas.jpg", "obsah", NasFixture.Later);
        _fx.SyncedInFolder(pictures, "Jinde.jpg", "v1");
        _fx.OnNas(@"Originals\Jinde.jpg", "v2 odjinud", NasFixture.Later);
        _fx.OnPc(@"Originals\Bez stavu.jpg", "z PC");
        _fx.OnNas(@"Originals\Bez stavu.jpg", "nenahraná práce");
        _fx.SyncedInFolder(pictures, "Smazaný na PC.jpg", "v1");
        File.Delete(_fx.Pc("Originals", "Smazaný na PC.jpg"));
        _fx.OnNas(@"Originals\Rýmy\Jen na NAS.pdf", "nabídka");

        var folder = Assert.Single((await CompareGroupAsync()).Folders);

        Assert.Equal(
            new[]
            {
                ("Jiný čas.jpg", NasDecision.SameContent),
                ("Převzatý.jpg", NasDecision.Adopt),
                (@"Sklep 2027\Nový.jpg", NasDecision.New),
                ("Změněný.jpg", NasDecision.Overwrite),
            },
            folder.Files.Select(file => (file.RelativePath, file.Decision)).Order());
        Assert.Equal(
            new[]
            {
                NotCopied("Originals", "Bez stavu.jpg", Format(Strings.Reason_NasCopyChangedElsewhere, Local(NasFixture.Earlier))),
                NotCopied("Originals", "Jinde.jpg", Format(Strings.Reason_NasCopyChangedElsewhere, Local(NasFixture.Later))),
            },
            folder.Problems.Select(problem => problem.Text));
        Assert.All(folder.Problems, problem => Assert.Equal(LogLevel.Warning, problem.Level));
        Assert.Equal(new[] { @"Rýmy\Jen na NAS.pdf" }, folder.OnlyOnNas);
    }

    /// <summary>A copy that is open and would be overwritten is skipped; one changed by something else is reported as that.</summary>
    [Fact]
    public async Task ManagedFolder_LockedOnNas()
    {
        var orders = _fx.AddFolder("Nabídky");
        _fx.SyncedInFolder(orders, "Nabídka 1.ods", "v1");
        _fx.OnPc(@"Nabídky\Nabídka 1.ods", "v2 z PC", NasFixture.Later);
        _fx.SyncedInFolder(orders, "Nabídka 2.ods", "v1");
        _fx.OnNas(@"Nabídky\Nabídka 2.ods", "v2 odjinud", NasFixture.Later);
        TempWorkspace.CreateLibreOfficeLock(_fx.Nas("Nabídky", "Nabídka 1.ods"), "Karel", "NOTEBOOK");
        TempWorkspace.CreateLibreOfficeLock(_fx.Nas("Nabídky", "Nabídka 2.ods"), "Karel", "NOTEBOOK");

        var folder = Assert.Single((await CompareGroupAsync()).Folders);

        Assert.Equal(
            new[]
            {
                NotCopied("Nabídky", "Nabídka 1.ods", Format(Strings.Reason_NasCopyLocked, ".~lock.Nabídka 1.ods#")),
                NotCopied("Nabídky", "Nabídka 2.ods", Format(Strings.Reason_NasCopyChangedElsewhere, Local(NasFixture.Later))),
            },
            folder.Problems.Select(problem => problem.Text));
        Assert.Empty(folder.Files);
        Assert.Empty(folder.OnlyOnNas);
    }

    [Fact]
    public async Task ManagedFolder_SkippedFilesAndLinks_AreLeftOut()
    {
        _fx.AddFolder();
        _fx.OnPc(@"Originals\Román A1.jpg", "obrázek");
        _fx.OnPc(@"Originals\Thumbs.db", "náhledy");
        _fx.OnPc(@"Originals\Stahuje se.jpg.part", "část");
        _fx.OnPc(@"Originals\@eaDir\Román A1.jpg", "náhled NAS");
        _fx.OnNas(@"Originals\@eaDir\Román A1.jpg", "náhled NAS");
        _fx.OnNas(@"Originals\Thumbs.db", "náhledy");

        var folder = Assert.Single((await CompareGroupAsync()).Folders);

        Assert.Equal(new[] { "Román A1.jpg" }, folder.Files.Select(file => file.RelativePath));
        Assert.Empty(folder.OnlyOnNas);
    }

    /// <summary>Before the first download the managed folder is not on the PC: its files on the NAS are not listed one by one.</summary>
    [Fact]
    public async Task ManagedFolder_MissingOnPc_IsNamedAsAWhole()
    {
        _fx.AddFolder();
        _fx.AddFolder("Ikony");
        _fx.OnNas(@"Originals\Román Z1.jpg", "z přechodného režimu");

        var group = await CompareGroupAsync();

        Assert.True(group.Folders[0].MissingOnPc);
        Assert.Empty(group.Folders[0].OnlyOnNas);
        Assert.False(group.Folders[1].MissingOnPc);
        Assert.False(group.HasWork);
    }

    [Fact]
    public async Task AFolderThatCannotBeRead_IsAProblem_TheOthersGoOn()
    {
        _fx.AddFolder();
        _fx.OnPc(@"Originals\Román A1.jpg", "obrázek");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPc(@"Current\Stav sklepu.ods", "1.8");
        _fx.OnNas(@"Current\Stav sklepu.ods", "1.7");
        _fx.OnNas(@"Originals\Román A1.jpg", "obrázek");
        using var reader = new HangingCheckReader();
        reader.Fail(_fx.Nas("Originals"), new UnauthorizedAccessException("přístup odepřen"));
        reader.Fail(_fx.Nas("Current"), new UnauthorizedAccessException("přístup odepřen"));

        var group = await CompareGroupAsync(_fx.Service(reader));

        Assert.Equal(NotCopied("UKÁZKA 1", _fx.Nas("Current"), "přístup odepřen"), Assert.Single(group.Problems).Text);
        Assert.Equal(NotCopied("Originals", _fx.Nas("Originals"), "přístup odepřen"), Assert.Single(group.Folders[0].Problems).Text);
        Assert.Empty(group.Folders[0].Files);
        Assert.Equal(new[] { (FolderKind.Working, NasDecision.New) }, Copies(group.Files[0]));
    }

    // ------------------------------------------------------------------ Root folder on the NAS

    [Fact]
    public async Task AMissingRootFolder_IsCreatedLater_EverythingIsNew()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");

        var group = await CompareGroupAsync();

        Assert.True(group.HasWork);
        Assert.False(Directory.Exists(_fx.Group.NasRoot));
    }

    [Fact]
    public async Task AMissingFolderAboveTheRootFolder_SkipsTheGroup()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.Group.NasRoot = Path.Combine(_fx.Ws.Nas, "překlep", "UKÁZKA 1");

        var group = await CompareGroupAsync();

        Assert.False(group.HasWork);
        Assert.Empty(group.Files);
        Assert.Equal(new NasProblem(LogLevel.Error, Format(Strings.Log_NasParentMissing, "UKÁZKA 1", Path.Combine(_fx.Ws.Nas, "překlep"))), Assert.Single(group.Problems));
    }

    [Fact]
    public async Task GroupsWithoutARootFolderOnNas_AreLeftOut()
    {
        _fx.Settings.Groups.Add(_fx.Ws.CreateGroup("Kancelář", false, "Nabídky.ods"));

        Assert.Equal(new[] { "UKÁZKA 1" }, (await _fx.CompareAsync()).Groups.Select(group => group.Group.Name));
    }

    [Fact]
    public async Task InTheTemporaryMode_NothingIsCompared()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.Settings.WorkingFoldersOnNas = true;
        using var reader = new HangingCheckReader();
        var probed = new List<string>();

        var plan = await _fx.CompareAsync(_fx.Service(reader, exists: path => { probed.Add(path); return true; }));

        Assert.Empty(plan.Groups);
        Assert.Empty(probed);
        Assert.Empty(reader.Read);
    }

    // ------------------------------------------------------------------ NAS that does not answer (docs/rozbor_m4.md, 9)

    /// <summary>The root is checked once for all groups; nothing else on the NAS is read.</summary>
    [Fact]
    public async Task NasOff_WaitsOnceForTheLimit_AndReadsNothing()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.AddGroup("Dílna", null, "Měsíční přehled.xlsx");
        _fx.Group.NasRoot = @"\\NAS\Prace\UKÁZKA 1";
        _fx.Settings.Groups[1].NasRoot = @"\\NAS\Prace\Dílna";
        var probed = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var release = new ManualResetEventSlim();
        using var reader = new HangingCheckReader();
        bool Exists(string path)
        {
            if (!path.StartsWith(@"\\NAS", StringComparison.Ordinal))
                return Directory.Exists(path);
            probed.Enqueue(path);
            release.Wait(TimeSpan.FromSeconds(30));
            return false;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var plan = await _fx.CompareAsync(_fx.Service(reader, Exists, probeTimeout: TimeSpan.FromSeconds(1)));
        watch.Stop();
        release.Set();

        Assert.All(plan.Groups, group => Assert.True(group.NasUnavailable));
        Assert.False(plan.HasWork);
        Assert.Equal(new UnavailableRoot(@"\\NAS\Prace", RootPlace.Nas, StoppedAnswering: false), Assert.Single(plan.Round.UnavailableRoots()));
        Assert.Equal(new[] { @"\\NAS\Prace" }, probed);
        Assert.Empty(reader.Read);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    /// <summary>A listing that hangs: the root stopped answering, the group waits for the next synchronization.</summary>
    [Fact]
    public async Task NasStopsAnsweringDuringTheComparison_TheGroupIsUnavailable()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnNas(@"Working\Stav sklepu.ods", "1.7");
        using var reader = new HangingCheckReader();
        reader.HangUnder(_fx.Nas("Current"));

        var plan = await _fx.CompareAsync(_fx.Service(reader, readTimeout: TimeSpan.FromSeconds(1)));

        Assert.True(Assert.Single(plan.Groups).NasUnavailable);
        Assert.True(Assert.Single(plan.Round.UnavailableRoots()).StoppedAnswering);
    }

    /// <summary>After an error the root is checked again: when it does not answer any more, it is the NAS, not the file.</summary>
    [Fact]
    public async Task NasGoneAfterAnError_TheGroupIsUnavailable()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "abc", NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", "xyz");
        var gone = false;
        _fx.OnPoint = (_, _) =>
        {
            gone = true;
            throw new IOException("síťový název už není dostupný");
        };

        var plan = await _fx.CompareAsync(_fx.Service(exists: path => !gone && Directory.Exists(path)));

        Assert.True(Assert.Single(plan.Groups).NasUnavailable);
        Assert.True(Assert.Single(plan.Round.UnavailableRoots()).StoppedAnswering);
    }

    [Fact]
    public async Task PcDriveThatDoesNotAnswer_SkipsTheGroupWithTheReason()
    {
        _fx.Group.PcRoot = @"X:\Úkoly\UKÁZKA 1";

        var group = await CompareGroupAsync(_fx.Service(exists: path => !path.StartsWith("X:", StringComparison.Ordinal) && Directory.Exists(path)));

        Assert.False(group.NasUnavailable);
        var reason = Format(Strings.Check_WorkingFoldersUnavailable_Disk, @"X:\Úkoly\UKÁZKA 1", 5);
        Assert.Equal(new NasProblem(LogLevel.Error, NotCopied("UKÁZKA 1", @"X:\Úkoly\UKÁZKA 1", reason)), Assert.Single(group.Problems));
    }

    // ------------------------------------------------------------------ Progress and no writes

    [Fact]
    public async Task Progress_CountsFilesAndFolders()
    {
        _fx.AddFolder();
        _fx.AddGroup("Dílna", Path.Combine(_fx.Ws.Nas, "překlep", "Dílna"), "Měsíční přehled.xlsx");
        _fx.AddGroup("Revize", null, "Revize.ods");
        var reports = new List<NasSyncProgress>();

        await _fx.Service().CompareAsync(_fx.Settings, _fx.State, new DirectProgress<NasSyncProgress>(reports.Add), TestContext.Current.CancellationToken);

        Assert.All(reports, report => Assert.Equal((NasSyncPhase.Comparing, 5), (report.Phase, report.Count)));
        Assert.Equal(new[] { 1, 2, 3, 5 }, reports.Select(report => report.Number));
    }

    [Fact]
    public async Task TheComparison_WritesNothing()
    {
        var pictures = _fx.AddFolder();
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8", NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", "1.7");
        _fx.OnBoth(@"Current\Stav sklepu.ods", "1.7");
        _fx.OnPc(@"Working\Měsíční přehled 2026-11.ods", "přehled");
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");
        _fx.OnNas(@"Backup\Stav sklepu 2025-12-12-10-30.ods", "loňská", new DateTime(2025, 12, 12, 9, 30, 0, DateTimeKind.Utc));
        _fx.OnPc(@"Originals\Nová\Román N1.jpg", "nový");
        _fx.SyncedInFolder(pictures, "Román A1.jpg", "v1");
        _fx.OnNas(@"Originals\Román A1.jpg", "v2 odjinud", NasFixture.Later);
        _fx.AddGroup("Dílna", null, "Měsíční přehled.xlsx");
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Server, _fx.Ws.Pc, _fx.Ws.Nas);
        var state = System.Text.Json.JsonSerializer.Serialize(_fx.State);

        var plan = await _fx.CompareAsync();

        Assert.True(plan.HasWork);
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Server, _fx.Ws.Pc, _fx.Ws.Nas));
        Assert.Equal(state, System.Text.Json.JsonSerializer.Serialize(_fx.State));
        Assert.False(Directory.Exists(Path.Combine(_fx.Ws.Nas, "Dílna")));
        Assert.Empty(_fx.Entries);
    }
}
