// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Diagnostics;
using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The check of the server and of the working folders (reference: ServerSyncServiceTests, the part Kontrola;
/// docs/rozbor_m2.md, 2–4). Server, PC and NAS are folders of a <see cref="TempWorkspace"/>.
/// </summary>
public sealed class ServerCheckTests : IDisposable
{
    private const string Seznam = "Seznam.ods";
    private readonly CheckFixture _fx = new(Seznam);
    private readonly HangingPaths _hanging = new();

    public void Dispose()
    {
        _hanging.Dispose();
        _fx.Dispose();
    }

    private async Task<FileCheckResult> CheckAsync(ServerSyncService? service = null) =>
        Assert.Single((await (service ?? _fx.Service()).CheckAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken)).Results);

    private async Task<FileCheckResult> CheckLocalAsync(ServerSyncService? service = null) =>
        Assert.Single((await (service ?? _fx.Service()).CheckLocalAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken)).Results);

    private static string LocalTime(DateTime utc) => utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private static string Sentences(params string[] sentences) => string.Join(" ", sentences);

    // ---------- From the reference ----------

    [Fact]
    public async Task NotDownloaded_WhenNoBaseline()
    {
        var result = await CheckAsync();

        Assert.Equal(FileState.NotDownloaded, result.State);
        Assert.Equal(FileStatusKind.Neutral, result.Kind);
        Assert.Equal(Sentences(Strings.Check_NotDownloaded, TextFormat.Format(Strings.Check_FolderNotCreatedYet, _fx.WorkingFolder)), result.Detail);
    }

    [Fact]
    public async Task NotDownloaded_WorkingCopyCopiedByHand()
    {
        TempWorkspace.WriteFile(_fx.WorkingFile(Seznam), "ruční kopie");

        var result = await CheckAsync();

        Assert.Equal(FileState.NotDownloaded, result.State);
        Assert.Equal(Strings.Check_NotDownloaded_WorkingExists, result.Detail);
        Assert.Null(result.PcModified);
    }

    [Fact]
    public async Task Downloaded_IsUnchanged()
    {
        _fx.Download(Seznam);

        var result = await CheckAsync();

        Assert.Equal(FileState.Ok, result.State);
        Assert.Equal(FileStatusKind.Ok, result.Kind);
        Assert.Equal(Strings.Check_Ok, result.Detail);
        Assert.False(result.PcModified);
        Assert.False(result.ServerModified);
    }

    [Fact]
    public async Task WorkingCopyModified_IsReadyToUpload()
    {
        _fx.Download(Seznam);
        TempWorkspace.WriteFile(_fx.WorkingFile(Seznam), "verze 2 z PC", DateTime.UtcNow);

        var result = await CheckAsync();

        Assert.Equal(FileState.ModifiedOnPc, result.State);
        Assert.Equal(FileStatusKind.Info, result.Kind);
        Assert.Equal(Strings.Check_ModifiedOnPc, result.Detail);
    }

    [Fact]
    public async Task WorkingCopySavedAgainWithSameContent_IsUnchanged()
    {
        _fx.Download(Seznam);
        File.SetLastWriteTimeUtc(_fx.WorkingFile(Seznam), DateTime.UtcNow);

        Assert.Equal(FileState.Ok, (await CheckAsync()).State);
    }

    [Fact]
    public async Task ServerChanged_IsChangedOnServerWithItsTime()
    {
        _fx.Download(Seznam);
        var saved = DateTime.UtcNow.AddMinutes(-5);
        TempWorkspace.WriteFile(_fx.ServerFile(Seznam), "zápisy kolegů", saved);

        var result = await CheckAsync();

        Assert.Equal(FileState.ChangedOnServer, result.State);
        Assert.Equal(FileStatusKind.Warning, result.Kind);
        Assert.Equal(TextFormat.Format(Strings.Check_ChangedOnServer, LocalTime(File.GetLastWriteTimeUtc(_fx.ServerFile(Seznam)))), result.Detail);
    }

    [Fact]
    public async Task BothChanged_IsConflict()
    {
        _fx.Download(Seznam);
        TempWorkspace.WriteFile(_fx.ServerFile(Seznam), "zápisy kolegů", DateTime.UtcNow.AddMinutes(-5));
        TempWorkspace.WriteFile(_fx.WorkingFile(Seznam), "úprava maker", DateTime.UtcNow);

        var result = await CheckAsync();

        Assert.Equal(FileState.Conflict, result.State);
        Assert.Equal(FileStatusKind.Error, result.Kind);
        Assert.Equal(TextFormat.Format(Strings.Check_Conflict, LocalTime(File.GetLastWriteTimeUtc(_fx.ServerFile(Seznam)))), result.Detail);
    }

    [Fact]
    public async Task OpenedByColleague_IsLockedWithWhoWhereAndSince()
    {
        _fx.Download(Seznam);
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Seznam), "Kája Novák", "PC-SKLEP", new DateTime(2026, 11, 30, 7, 45, 0));

        var result = await CheckAsync(_fx.Service(clock: new FixedClock(new DateTime(2026, 11, 30, 9, 0, 0))));

        Assert.Equal(FileState.Locked, result.State);
        Assert.Equal(FileStatusKind.Error, result.Kind);
        Assert.Equal("Kája Novák", result.ServerLock?.User);
        Assert.Equal(TextFormat.Format(Strings.Check_ServerLocked, result.ServerLock!.Describe()), result.Detail);
        Assert.Contains("PC-SKLEP", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServerDoesNotAnswer_IsServerUnavailableWithinTheLimit()
    {
        _fx.Download(Seznam);
        TempWorkspace.WriteFile(_fx.WorkingFile(Seznam), "verze 2 z PC", DateTime.UtcNow);
        // In the workspace the server and the PC share the disk; the folders of the server do not answer.
        var service = _fx.Service(exists: _hanging.Under(_fx.Ws.Server), probeTimeout: TimeSpan.FromMilliseconds(200));
        var stopwatch = Stopwatch.StartNew();

        var round = await service.CheckAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        stopwatch.Stop();
        var result = Assert.Single(round.Results);
        Assert.Equal(FileState.ServerUnavailable, result.State);
        Assert.Equal(Sentences(TextFormat.Format(Strings.Check_ServerUnavailable, 1), Strings.Check_NotUploadedChanges), result.Detail);
        Assert.True(result.PcModified);
        Assert.False(result.ServerChecked);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"The check waited {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task CheckAfterStart_DoesNotTouchTheServer()
    {
        _fx.Download(Seznam);
        TempWorkspace.WriteFile(_fx.WorkingFile(Seznam), "verze 2 z PC", DateTime.UtcNow);
        File.Delete(_fx.ServerFile(Seznam));
        var reader = new HangingCheckReader();
        using var _ = reader;
        var probed = new List<string>();

        var result = await CheckLocalAsync(_fx.Service(reader, exists: path => { lock (probed) probed.Add(path); return Directory.Exists(path); }));

        Assert.Equal(FileState.NotChecked, result.State);
        Assert.Equal(FileStatusKind.Info, result.Kind);
        Assert.True(result.PcModified);
        Assert.False(result.ServerChecked);
        Assert.Equal(Strings.Check_ModifiedNotChecked, result.Detail);
        Assert.DoesNotContain(probed, path => path.StartsWith(_fx.Ws.Server, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(reader.Read, path => path.StartsWith(_fx.Ws.Server, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CheckAfterStart_UnchangedCopyIsNotChecked()
    {
        _fx.Download(Seznam);

        var result = await CheckLocalAsync();

        Assert.Equal(FileState.NotChecked, result.State);
        Assert.Equal(FileStatusKind.Neutral, result.Kind);
        Assert.Equal(Strings.Check_NotChecked, result.Detail);
    }

    // ---------- New in StorageFerry ----------

    [Fact]
    public async Task FileMissingOnServer_WithBaseline()
    {
        _fx.Download(Seznam);
        File.Delete(_fx.ServerFile(Seznam));

        var result = await CheckAsync();

        Assert.Equal(FileState.ServerFileMissing, result.State);
        Assert.Equal(FileStatusKind.Warning, result.Kind);
        Assert.Equal(Strings.Check_ServerFileMissing, result.Detail);
    }

    [Fact]
    public async Task MainFolderMissing_IsMissingOnServerNotNew()
    {
        // The application never creates the main folder, so a working copy without it cannot become a new file.
        TempWorkspace.WriteFile(_fx.WorkingFile(Seznam), "jen na PC");
        Directory.Delete(_fx.Group.ServerRoot, recursive: true);

        var result = await CheckAsync();

        Assert.Equal(FileState.ServerFileMissing, result.State);
        Assert.Equal(TextFormat.Format(Strings.Check_ServerMainFolderMissing, _fx.Group.ServerRoot), result.Detail);
    }

    [Fact]
    public async Task OnlyWorkingCopyWithoutBaseline_IsNewOnPc()
    {
        File.Delete(_fx.ServerFile(Seznam));
        TempWorkspace.WriteFile(_fx.WorkingFile(Seznam), "nový štítek");

        var result = await CheckAsync();

        Assert.Equal(FileState.NewOnPc, result.State);
        Assert.Equal(FileStatusKind.Info, result.Kind);
        Assert.Equal(Strings.Check_NewOnPc, result.Detail);
    }

    [Fact]
    public async Task WorkingCopyMissing_WithBaseline()
    {
        _fx.Download(Seznam);
        File.Delete(_fx.WorkingFile(Seznam));

        var result = await CheckAsync();

        Assert.Equal(FileState.PcFileMissing, result.State);
        Assert.Equal(FileStatusKind.Warning, result.Kind);
        Assert.Equal(Strings.Check_PcFileMissing, result.Detail);
    }

    [Fact]
    public async Task OpenWorkingCopy_IsOnlyASentence()
    {
        _fx.Download(Seznam);
        TempWorkspace.CreateLibreOfficeLock(_fx.WorkingFile(Seznam), "Karel", "PC-DOMA", DateTime.Now.AddMinutes(-10));

        var result = await CheckAsync();

        Assert.Equal(FileState.Ok, result.State);
        Assert.Equal("PC-DOMA", result.WorkingLock?.Host);
        Assert.Equal(Sentences(Strings.Check_Ok, TextFormat.Format(Strings.Check_WorkingLocked, result.WorkingLock!.Describe())), result.Detail);
    }

    [Fact]
    public async Task CopyInCurrentModifiedOrOpen_IsOnlyASentence()
    {
        _fx.Download(Seznam);
        TempWorkspace.WriteFile(_fx.CurrentFile(Seznam), "omylem upraveno v Aktuální", DateTime.UtcNow);
        TempWorkspace.CreateOfficeOwnerFile(_fx.CurrentFile(Seznam), "Kája");

        var result = await CheckAsync();

        Assert.Equal(FileState.Ok, result.State);
        Assert.True(result.CurrentModified);
        Assert.Equal(
            Sentences(
                Strings.Check_Ok,
                TextFormat.Format(Strings.Check_CurrentModified, "Current", "Backup"),
                TextFormat.Format(Strings.Check_CurrentLocked, "Current", result.CurrentLock!.Describe())),
            result.Detail);
    }

    [Fact]
    public async Task LockOnServerAndModifiedWorkingCopy_SaysBoth()
    {
        _fx.Download(Seznam);
        TempWorkspace.WriteFile(_fx.WorkingFile(Seznam), "rozpracováno", DateTime.UtcNow);
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Seznam), "Kája Novák", "PC-SKLEP", DateTime.Now);

        var result = await CheckAsync();

        Assert.Equal(FileState.Locked, result.State);
        Assert.Equal(Sentences(TextFormat.Format(Strings.Check_ServerLocked, result.ServerLock!.Describe()), Strings.Check_NotUploadedChanges), result.Detail);
    }

    [Fact]
    public async Task LockOfThisComputerWithoutLibreOffice_GetsTheAdvice()
    {
        _fx.Download(Seznam);
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Seznam), "Karel", Environment.MachineName, DateTime.Now);

        var result = await CheckAsync(_fx.Service(processes: new FakeProcessList()));

        Assert.Equal(
            Sentences(
                TextFormat.Format(Strings.Check_ServerLocked, result.ServerLock!.Describe()),
                TextFormat.Format(Strings.Lock_LeftAfterCrash, Strings.Lock_App_LibreOffice, ".~lock.Seznam.ods#")),
            result.Detail);
    }

    [Fact]
    public async Task LockOfThisComputerWithLibreOfficeRunning_HasNoAdvice()
    {
        _fx.Download(Seznam);
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Seznam), "Karel", Environment.MachineName, DateTime.Now);

        var result = await CheckAsync(_fx.Service(processes: new FakeProcessList("soffice.bin")));

        Assert.Equal(TextFormat.Format(Strings.Check_ServerLocked, result.ServerLock!.Describe()), result.Detail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkingFoldersDoNotAnswer_HaveTheirOwnStatusFirst(bool temporaryMode)
    {
        _fx.Download(Seznam);
        _fx.Settings.WorkingFoldersOnNas = temporaryMode;
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Seznam), "Kája Novák", "PC-SKLEP", DateTime.Now);
        var service = _fx.Service(exists: _hanging.Under(_fx.Ws.Pc), probeTimeout: TimeSpan.FromMilliseconds(200));

        var round = await service.CheckAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        var result = Assert.Single(round.Results);
        Assert.Equal(FileState.WorkingFoldersUnavailable, result.State);
        Assert.Equal(FileStatusKind.Error, result.Kind);
        Assert.False(result.WorkingChecked);
        var unavailable = temporaryMode ? Strings.Check_WorkingFoldersUnavailable_Nas : Strings.Check_WorkingFoldersUnavailable_Disk;
        Assert.Equal(
            Sentences(TextFormat.Format(unavailable, _fx.Group.PcRoot, 1), TextFormat.Format(Strings.Check_ServerLocked, result.ServerLock!.Describe())),
            result.Detail);
    }

    [Fact]
    public async Task RootsThatDoNotAnswer_AreWaitedForOnceAndTogether()
    {
        var office = _fx.Ws.CreateGroup("Kancelář", false, "Nabídky.ods");
        _fx.Settings.Groups.Add(office);
        var service = _fx.Service(exists: _hanging.Everything(), probeTimeout: TimeSpan.FromMilliseconds(400));
        var stopwatch = Stopwatch.StartNew();

        var round = await service.CheckAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        stopwatch.Stop();
        Assert.All(round.Results, result => Assert.Equal(FileState.WorkingFoldersUnavailable, result.State));
        // All roots are one disk here, checked once for the working folders and once for the server – at the same time.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(400 * 3), $"The check waited {stopwatch.Elapsed}.");
        Assert.Equal(new[] { RootPlace.Server, RootPlace.WorkingFolders }, round.UnavailableRoots.Select(root => root.Place));
        Assert.All(round.UnavailableRoots, root => Assert.False(root.StoppedAnswering));
    }

    [Fact]
    public async Task ServerStopsAnsweringDuringTheCheck_OtherFilesDoNotWaitAgain()
    {
        var group = _fx.Ws.CreateGroup("Kancelář", false, "A.ods", "B.ods", "C.ods", "D.ods");
        _fx.Settings.Groups.Clear();
        _fx.Settings.Groups.Add(group);
        using var reader = new HangingCheckReader();
        reader.HangUnder(group.ServerRoot);
        var service = _fx.Service(reader, readTimeout: TimeSpan.FromMilliseconds(300));
        var stopwatch = Stopwatch.StartNew();

        var round = await service.CheckAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        stopwatch.Stop();
        Assert.Equal(4, round.Results.Count);
        Assert.All(round.Results, result =>
        {
            Assert.Equal(FileState.ServerUnavailable, result.State);
            Assert.StartsWith(TextFormat.Format(Strings.Check_StoppedAnswering, group.ServerRoot, 1), result.Detail, StringComparison.Ordinal);
        });
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(300 * 3), $"The check waited {stopwatch.Elapsed}.");
        var root = Assert.Single(round.UnavailableRoots);
        Assert.True(root.StoppedAnswering);
        Assert.Equal(RootPlace.Server, root.Place);
    }

    [Fact]
    public async Task SameSizeAndTimeWithinTwoSeconds_NeedsNoHash()
    {
        _fx.Download(Seznam);
        File.SetLastWriteTimeUtc(_fx.WorkingFile(Seznam), File.GetLastWriteTimeUtc(_fx.WorkingFile(Seznam)).AddMilliseconds(1500));
        using var reader = new HangingCheckReader();

        var result = await CheckAsync(_fx.Service(reader));

        Assert.Equal(FileState.Ok, result.State);
        Assert.Equal(0, reader.Hashes);
    }

    [Fact]
    public async Task TimeShiftedByAnHourWithSameContent_HashDecidesUnchanged()
    {
        // FAT and exFAT on a NAS shift the time by an hour at the change of the summer time (docs/rozbor_m2.md, 2.3).
        _fx.Download(Seznam);
        File.SetLastWriteTimeUtc(_fx.WorkingFile(Seznam), File.GetLastWriteTimeUtc(_fx.WorkingFile(Seznam)).AddHours(1));
        using var reader = new HangingCheckReader();

        var result = await CheckAsync(_fx.Service(reader));

        Assert.Equal(FileState.Ok, result.State);
        Assert.Equal(1, reader.Hashes);
    }

    [Fact]
    public async Task VersionsFromTheSubject()
    {
        File.Delete(_fx.ServerFile(Seznam));
        DocumentInfoReaderTests.CreateDocument(_fx.ServerFile(Seznam), "2.4");
        Directory.CreateDirectory(_fx.WorkingFolder);
        DocumentInfoReaderTests.CreateDocument(_fx.WorkingFile(Seznam), "2.3");

        var result = await CheckAsync();

        Assert.Equal("2.3", result.PcVersion);
        Assert.Equal("2.4", result.ServerVersion);
        Assert.True(result.ServerChecked);
        Assert.True(result.WorkingChecked);
    }

    /// <summary>
    /// A forged document of a few kB kept the read of its Subject busy past the read limit, and the server was then
    /// unavailable also for every file after it (docs/bezpecnost.md, finding 2).
    /// </summary>
    [Fact]
    public async Task ForgedDocument_HasNoVersionAndTheServerStaysAvailable()
    {
        const string Cenik = "Ceník.ods";
        using var fx = new CheckFixture(Seznam, Cenik);
        File.Delete(fx.ServerFile(Seznam));
        DocumentInfoReaderTests.CreateDeeplyNested(fx.ServerFile(Seznam), 110_000);
        File.Delete(fx.ServerFile(Cenik));
        DocumentInfoReaderTests.CreateDocument(fx.ServerFile(Cenik), "2.4");

        var round = await fx.Service().CheckAsync(fx.Items, fx.State, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(round.UnavailableRoots);
        Assert.Equal(new[] { (FileState.NotDownloaded, (string?)null), (FileState.NotDownloaded, "2.4") }, round.Results.Select(result => (result.State, result.ServerVersion)));
    }

    /// <summary>The same for a document whose list of items is too long to be read (docs/rozbor_m4c.md, 11, answer 7).</summary>
    [Fact]
    public async Task DocumentWithTooManyItems_HasNoVersionAndTheServerStaysAvailable()
    {
        const string Cenik = "Ceník.ods";
        using var fx = new CheckFixture(Seznam, Cenik);
        File.Delete(fx.ServerFile(Seznam));
        DocumentInfoReaderTests.CreateWithPictures(fx.ServerFile(Seznam), 30_000);
        File.Delete(fx.ServerFile(Cenik));
        DocumentInfoReaderTests.CreateDocument(fx.ServerFile(Cenik), "2.4");

        var round = await fx.Service().CheckAsync(fx.Items, fx.State, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(round.UnavailableRoots);
        Assert.Equal(new[] { (FileState.NotDownloaded, (string?)null), (FileState.NotDownloaded, "2.4") }, round.Results.Select(result => (result.State, result.ServerVersion)));
    }

    // ---------- What the check reads only once (docs/rozbor_m3.md, 22.4, variant A) ----------

    [Fact]
    public async Task LockContent_IsReadOnce_WhileTheLockStaysTheSame()
    {
        _fx.Download(Seznam);
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Seznam), "Kája Novák", "PC-SKLEP");
        using var reader = new HangingCheckReader();
        var service = _fx.Service(reader);

        for (var round = 0; round < 3; round++)
        {
            var result = await CheckAsync(service);
            Assert.Equal(FileState.Locked, result.State);
            Assert.Equal("Kája Novák", result.ServerLock?.User);
            Assert.Equal("PC-SKLEP", result.ServerLock?.Host);
        }

        Assert.Single(reader.Locks);

        // After a start of the application it is read again.
        await CheckAsync(_fx.Service(reader));
        Assert.Equal(2, reader.Locks.Count);
    }

    [Fact]
    public async Task LockContent_IsReadAgain_WhenTheTimeOfTheLockChanges()
    {
        _fx.Download(Seznam);
        var lockPath = TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Seznam), "Kája Novák", "PC-SKLEP");
        File.SetLastWriteTimeUtc(lockPath, DateTime.UtcNow.AddMinutes(-3));
        using var reader = new HangingCheckReader();
        var service = _fx.Service(reader);
        await CheckAsync(service);

        // The colleague closed the document and another one opened it: a lock of the same size, but new.
        File.Delete(lockPath);
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Seznam), "Jana Nováková", "PC-SKLEP");
        File.SetLastWriteTimeUtc(lockPath, DateTime.UtcNow.AddMinutes(-1));
        var result = await CheckAsync(service);

        Assert.Equal("Jana Nováková", result.ServerLock?.User);
        Assert.Equal(2, reader.Locks.Count);
    }

    [Fact]
    public async Task LockContent_IsReadAgain_WhenTheSizeOfTheLockChanges()
    {
        _fx.Download(Seznam);
        var lockPath = TempWorkspace.CreateLibreOfficeLock(_fx.WorkingFile(Seznam), "Karel", "PC-DOMA");
        var time = DateTime.UtcNow.AddMinutes(-3);
        File.SetLastWriteTimeUtc(lockPath, time);
        using var reader = new HangingCheckReader();
        var service = _fx.Service(reader);
        await CheckLocalAsync(service);

        TempWorkspace.CreateLibreOfficeLock(_fx.WorkingFile(Seznam), "Kája Dvořáček", "PC-DOMA");
        File.SetLastWriteTimeUtc(lockPath, time);
        var result = await CheckLocalAsync(service);

        Assert.Equal("Kája Dvořáček", result.WorkingLock?.User);
        Assert.Equal(2, reader.Locks.Count);
    }

    [Fact]
    public async Task LockContent_ThatCouldNotBeRead_IsReadAgainNextTime()
    {
        _fx.Download(Seznam);
        var lockPath = TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Seznam), "Kája Novák", "PC-SKLEP");
        using var reader = new HangingCheckReader();
        reader.Fail(lockPath, new IOException("Zámek se právě zapisuje."));
        var service = _fx.Service(reader);

        var first = await CheckAsync(service);
        reader.Heal(lockPath);
        var second = await CheckAsync(service);

        Assert.Equal(FileState.Locked, first.State);
        Assert.Null(first.ServerLock?.User);
        Assert.Equal("Kája Novák", second.ServerLock?.User);
        Assert.Equal(2, reader.Locks.Count);
    }

    [Fact]
    public async Task Subject_IsReadOnlyWhenTheDocumentChanged()
    {
        File.Delete(_fx.ServerFile(Seznam));
        DocumentInfoReaderTests.CreateDocument(_fx.ServerFile(Seznam), "2.4");
        Directory.CreateDirectory(_fx.WorkingFolder);
        DocumentInfoReaderTests.CreateDocument(_fx.WorkingFile(Seznam), "2.3");
        using var reader = new HangingCheckReader();
        var service = _fx.Service(reader);

        await CheckAsync(service);
        var again = await CheckAsync(service);
        Assert.Equal("2.3", again.PcVersion);
        Assert.Equal("2.4", again.ServerVersion);
        Assert.Equal(2, reader.Subjects.Count);

        // A colleague saved a new version on the server.
        File.Delete(_fx.ServerFile(Seznam));
        DocumentInfoReaderTests.CreateDocument(_fx.ServerFile(Seznam), "2.5");
        File.SetLastWriteTimeUtc(_fx.ServerFile(Seznam), DateTime.UtcNow.AddMinutes(1));
        var changed = await CheckAsync(service);

        Assert.Equal("2.3", changed.PcVersion);
        Assert.Equal("2.5", changed.ServerVersion);
        Assert.Equal(3, reader.Subjects.Count);
        Assert.Single(reader.Subjects, path => path == _fx.WorkingFile(Seznam));
    }

    [Fact]
    public async Task Subject_OfADocumentWithoutIt_IsRememberedToo()
    {
        File.Delete(_fx.ServerFile(Seznam));
        DocumentInfoReaderTests.CreateDocument(_fx.ServerFile(Seznam), " ");
        using var reader = new HangingCheckReader();
        var service = _fx.Service(reader);

        await CheckAsync(service);
        var again = await CheckAsync(service);

        Assert.Null(again.ServerVersion);
        Assert.Single(reader.Subjects);
    }

    [Fact]
    public async Task Subject_ThatCouldNotBeRead_IsNotShownAndIsReadAgainNextTime()
    {
        File.Delete(_fx.ServerFile(Seznam));
        DocumentInfoReaderTests.CreateDocument(_fx.ServerFile(Seznam), "2.4");
        using var reader = new HangingCheckReader();
        var service = _fx.Service(reader);

        // Another program holds the document without sharing (or the network fails during the read): no version this
        // time, no error of the file – and the next check does not take "no version" from the memory (docs/rozbor_m3.md, 22.8).
        FileCheckResult first;
        using (new FileStream(_fx.ServerFile(Seznam), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            first = await CheckAsync(service);
        var next = await CheckAsync(service);
        var third = await CheckAsync(service);

        Assert.NotEqual(FileState.Error, first.State);
        Assert.Null(first.ServerVersion);
        Assert.Equal("2.4", next.ServerVersion);
        Assert.Equal("2.4", third.ServerVersion);
        Assert.Equal(2, reader.Subjects.Count);
    }

    [Fact]
    public async Task PathsThatCannotBeDerived_AreError()
    {
        _fx.Group.ServerRoot = "nesmysl";

        var result = await CheckAsync();

        Assert.Equal(FileState.Error, result.State);
        Assert.Equal(Strings.Check_FoldersInvalid, result.Detail);
    }

    [Fact]
    public async Task ReadThatFails_IsErrorOfThisFileOnly()
    {
        var office = _fx.Ws.CreateGroup("Kancelář", false, "Nabídky.ods");
        _fx.Settings.Groups.Add(office);
        _fx.Download(Seznam);
        using var reader = new HangingCheckReader();
        reader.Fail(_fx.WorkingFile(Seznam), new UnauthorizedAccessException("Přístup odepřen."));

        var round = await _fx.Service(reader).CheckAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(FileState.Error, round.Results[0].State);
        Assert.Equal(TextFormat.Format(Strings.Check_Error, "Přístup odepřen."), round.Results[0].Detail);
        Assert.Equal("Přístup odepřen.", round.Results[0].ErrorMessage);
        Assert.Equal(FileState.NotDownloaded, round.Results[1].State);
    }

    [Fact]
    public async Task Progress_CountsTheFiles()
    {
        _fx.Settings.Groups.Add(_fx.Ws.CreateGroup("Kancelář", false, "A.ods", "B.ods"));
        var reported = new List<int>();

        await _fx.Service().CheckAsync(_fx.Items, _fx.State, new SynchronousProgress(reported.Add), TestContext.Current.CancellationToken);

        Assert.Equal(new[] { 1, 2, 3 }, reported);
    }

    [Fact]
    public async Task Check_AddsNothingToTheState()
    {
        await _fx.Service().CheckAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(_fx.State.Files);
    }

    // ---------- Unmanaged files (docs/rozbor_m2.md, 8) ----------

    [Fact]
    public async Task UnmanagedFiles_OfCurrentAndWorking()
    {
        _fx.Group.Files.Add(new TrackedFile { FileName = "Starý souhrn.ods", IsActive = false });
        _fx.Download(Seznam);
        TempWorkspace.WriteFile(_fx.WorkingFile("Seznam (1).ods"), "kopie");
        TempWorkspace.WriteFile(_fx.WorkingFile("Starý souhrn.ods"), "neaktivní, ale spravovaný");
        TempWorkspace.WriteFile(_fx.WorkingFile("lu1234.tmp"), "dočasný");
        TempWorkspace.CreateLibreOfficeLock(_fx.WorkingFile(Seznam), "Karel", "PC-DOMA");
        TempWorkspace.WriteFile(_fx.WorkingFile("desktop.ini"), "[.ShellClassInfo]");
        File.SetAttributes(_fx.WorkingFile("desktop.ini"), FileAttributes.Hidden | FileAttributes.System);
        Directory.CreateDirectory(Path.Combine(_fx.WorkingFolder, "Podsložka"));
        TempWorkspace.WriteFile(_fx.CurrentFile("Souhrn 2026-10.ods"), "minulý měsíc");

        var round = await _fx.Service().CheckLocalAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(
            new[]
            {
                new UnmanagedFolder("UKÁZKA 1", "Current", _fx.CurrentFolder, ["Souhrn 2026-10.ods"]),
                new UnmanagedFolder("UKÁZKA 1", "Working", _fx.WorkingFolder, ["Seznam (1).ods"]),
            },
            round.Unmanaged,
            new UnmanagedFolderComparer());
    }

    [Fact]
    public async Task UnmanagedFiles_NoneInFoldersThatDoNotExist()
    {
        var round = await _fx.Service().CheckAsync(_fx.Items, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(round.Unmanaged);
    }

    // ---------- Open both folders ----------

    [Fact]
    public async Task ProbeForOpening_FolderAndFile()
    {
        _fx.Download(Seznam);
        var service = _fx.Service();

        Assert.Equal((DirectoryState.Exists, true), await service.ProbeForOpeningAsync(_fx.WorkingFolder, _fx.WorkingFile(Seznam)));
        Assert.Equal((DirectoryState.Exists, false), await service.ProbeForOpeningAsync(_fx.WorkingFolder, _fx.WorkingFile("Jiný.ods")));
        Assert.Equal((DirectoryState.Missing, false), await service.ProbeForOpeningAsync(Path.Combine(_fx.Group.PcRoot, "Chybí"), Path.Combine(_fx.Group.PcRoot, "Chybí", Seznam)));
    }

    [Fact]
    public async Task ProbeForOpening_FolderThatHangs_IsUnavailableWithinTheLimit()
    {
        var service = _fx.Service(exists: _hanging.Under(_fx.Ws.Server), probeTimeout: TimeSpan.FromMilliseconds(200));

        Assert.Equal((DirectoryState.Unavailable, false), await service.ProbeForOpeningAsync(_fx.Group.ServerRoot, _fx.ServerFile(Seznam)));
    }

    private sealed class SynchronousProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private sealed class UnmanagedFolderComparer : IEqualityComparer<UnmanagedFolder>
    {
        public bool Equals(UnmanagedFolder? x, UnmanagedFolder? y) =>
            x is not null && y is not null && x.Group == y.Group && x.FolderName == y.FolderName
            && string.Equals(x.Folder, y.Folder, StringComparison.OrdinalIgnoreCase) && x.Files.SequenceEqual(y.Files);

        public int GetHashCode(UnmanagedFolder obj) => obj.FolderName.GetHashCode(StringComparison.Ordinal);
    }
}

