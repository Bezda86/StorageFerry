// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The managed folders in the synchronization to the NAS (docs/rozbor_m4.md, 6): new and changed files without backups, a
/// copy changed by something else that is never overwritten, the files that are only on the NAS, an error in every step and
/// a NAS that stops answering. The decisions are in <see cref="NasCompareTests"/>.
/// </summary>
public sealed class NasSyncFolderTests : IDisposable
{
    private const string Stav = "Stav sklepu.ods";
    private readonly NasFixture _fx = new(Stav);
    private readonly ManagedFolder _pictures;

    public NasSyncFolderTests() => _pictures = _fx.AddFolder();

    public void Dispose() => _fx.Dispose();

    private string LogFile => File.Exists(_fx.LogPath) ? File.ReadAllText(_fx.LogPath) : string.Empty;

    private static string Format(string text, params object?[] arguments) => TextFormat.Format(text, arguments);

    private static string Local(DateTime utc) => utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private string Copied(int added, int changed, string folder = "Originals")
    {
        var parts = new List<string>();
        if (added > 0)
            parts.Add(Format(Strings.Log_Part_New, added));
        if (changed > 0)
            parts.Add(Format(Strings.Log_Part_Changed, changed));
        return "Success: " + Format(Strings.Log_NasCopied, folder, string.Join(", ", parts), _fx.Nas(folder));
    }

    private static string NotCopied(string file, string reason, string level = "Warning", string folder = "Originals") =>
        level + ": " + Format(Strings.Log_NasNotCopied, folder, file, reason);

    private static string ChangedElsewhere(string file, DateTime savedUtc) =>
        NotCopied(file, Format(Strings.Reason_NasCopyChangedElsewhere, Local(savedUtc)));

    private static string Created(string folder) => "Info: " + Format(Strings.Log_FolderCreated, folder);

    private static string Done(int done, int skipped = 0, int failed = 0)
    {
        var summary = new OperationSummary { Done = done, Skipped = skipped, Failed = failed };
        return summary.Level + ": " + Format(Strings.Log_NasSyncDone, summary.Text);
    }

    private NasCopyFacts? StateOf(string relativePath) => _fx.State.Nas.FindFolder(_pictures.Id, _fx.Nas("Originals"))?.Find(relativePath);

    private string OnNas(string relativePath) => File.ReadAllText(_fx.Nas("Originals", relativePath));

    /// <summary>
    /// A name that is no name of a file (docs/bezpecnost.md, finding 6): from the PC it is not copied and the log says why,
    /// on the NAS it is one of the files that are only there.
    /// </summary>
    [Fact]
    public async Task ItemWithAnInvalidName_IsNotCopiedAndReported()
    {
        const string Forged = @"..\Working\Podvržený.ods";
        _fx.OnPc(@"Originals\Román A1.jpg", "foto");
        _fx.OnPc(@"Working\Podvržený.ods", "podvržený");
        FolderEntry entry = new(Forged, 11, DateTime.UtcNow, FileAttributes.Archive);

        await _fx.SyncAsync(service: _fx.Service(new ForgedCheckReader(_fx.Pc("Originals"), entry)));

        Assert.Contains(NotCopied(_fx.Pc("Originals", Forged), Strings.Reason_InvalidName), _fx.TakeLog());
        Assert.Equal([_fx.Nas("Originals", "Román A1.jpg")], Directory.GetFiles(_fx.Group.NasRoot, "*", SearchOption.AllDirectories));

        await _fx.SyncAsync(service: _fx.Service(new ForgedCheckReader(_fx.Nas("Originals"), entry)));

        Assert.Contains("Warning: " + Format(Strings.Log_NasOnlyOnNas, "Originals", 1, _fx.Nas("Originals", Forged)), _fx.TakeLog());
        Assert.Equal([_fx.Nas("Originals", "Román A1.jpg")], Directory.GetFiles(_fx.Group.NasRoot, "*", SearchOption.AllDirectories));
    }

    // ------------------------------------------------------------------ New and changed files (6.1, 6.2)

    /// <summary>The missing folders are created only because of a file; the content and the time are the same as on the PC.</summary>
    [Fact]
    public async Task NewFiles_AreCopiedWithTheirFolders()
    {
        _fx.OnPc(@"Originals\Román A1.jpg", "A1", NasFixture.Later);
        _fx.OnPc(@"Originals\Sklep 2027\Román B1.jpg", "B1");
        _fx.OnPc(@"Originals\Sklep 2027\Horní\Román C1.jpg", "C1");
        Directory.CreateDirectory(_fx.Pc("Originals", "Prázdná"));

        await _fx.SyncAsync();

        Assert.Equal(
            new[] { (@"Originals\Román A1.jpg", "A1"), (@"Originals\Sklep 2027\Horní\Román C1.jpg", "C1"), (@"Originals\Sklep 2027\Román B1.jpg", "B1") },
            _fx.FilesOnNas().Select(pair => (pair.Key, pair.Value)));
        Assert.Equal(NasFixture.Later, File.GetLastWriteTimeUtc(_fx.Nas("Originals", "Román A1.jpg")));
        Assert.False(Directory.Exists(_fx.Nas("Originals", "Prázdná")));
        Assert.Equal(
            new[]
            {
                Created(_fx.Group.NasRoot),
                Created(_fx.Nas("Originals")),
                "Info: " + Format(Strings.Log_FolderCreatedOnPc_OnNas, "Originals", @"Sklep 2027, Sklep 2027\Horní"),
                Copied(3, 0),
                Done(3),
            },
            _fx.TakeLog());
        Assert.Contains(Format(Strings.Log_NasFolderFileCopied, "Originals", @"Sklep 2027\Román B1.jpg", _fx.Nas("Originals", "Sklep 2027", "Román B1.jpg"), Strings.Log_FolderFile_New), LogFile, StringComparison.Ordinal);
        Assert.Equal((NasFixture.Later, 2L, FileOps.ComputeHash(_fx.Pc("Originals", "Román A1.jpg"))), (StateOf("Román A1.jpg")!.LastWriteUtc!.Value, StateOf("Román A1.jpg")!.Length!.Value, StateOf("Román A1.jpg")!.Hash));
        Assert.Empty(_fx.TempFilesLeft());

        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Nas, _fx.Ws.Pc);
        await _fx.SyncAsync();
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Nas, _fx.Ws.Pc));
        Assert.Equal(new[] { "Success: " + Strings.Log_NasUpToDate }, _fx.TakeLog());
    }

    /// <summary>Changed on the PC, or only with another time on the NAS: overwritten, and no backup of it is anywhere.</summary>
    [Fact]
    public async Task ChangedFiles_AreOverwrittenWithoutABackup_AlsoAfterARestart()
    {
        _fx.SyncedInFolder(_pictures, "Román A1.jpg", "A1");
        _fx.SyncedInFolder(_pictures, "Román A2.jpg", "A2");
        _fx.RestartWithState();
        _fx.OnPc(@"Originals\Román A1.jpg", "A1 nově", NasFixture.Later);
        _fx.OnNas(@"Originals\Román A2.jpg", "A2", NasFixture.Later);

        await _fx.SyncAsync();

        Assert.Equal(new[] { (@"Originals\Román A1.jpg", "A1 nově"), (@"Originals\Román A2.jpg", "A2") }, _fx.FilesOnNas().Select(pair => (pair.Key, pair.Value)));
        Assert.Equal(NasFixture.Earlier, File.GetLastWriteTimeUtc(_fx.Nas("Originals", "Román A2.jpg")));
        Assert.Equal(new[] { Copied(0, 2), Done(2) }, _fx.TakeLog());
        Assert.Contains(Format(Strings.Log_NasFolderFileCopied, "Originals", "Román A1.jpg", _fx.Nas("Originals", "Román A1.jpg"), Strings.Log_FolderFile_Overwritten), LogFile, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSameWithoutState_IsAdopted()
    {
        _fx.OnBoth(@"Originals\Román A1.jpg", "A1");

        await _fx.SyncAsync();

        Assert.Equal((NasFixture.Earlier, 2L, null), (StateOf("Román A1.jpg")!.LastWriteUtc!.Value, StateOf("Román A1.jpg")!.Length!.Value, StateOf("Román A1.jpg")!.Hash));
        Assert.Equal(new[] { "Success: " + Strings.Log_NasUpToDate }, _fx.TakeLog());
        Assert.DoesNotContain(_fx.Points, point => point.Point == OperationPoint.NasRename);
    }

    // ------------------------------------------------------------------ Changed by something else (6.3)

    /// <summary>
    /// A copy changed on the NAS, with or without state, is never overwritten – not even by the tenth synchronization, also
    /// with another change on the PC. After the user deletes it, the version from the PC is copied.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedBySomethingElse_IsNeverOverwritten_UntilItIsDeleted(bool synced)
    {
        if (synced)
            _fx.SyncedInFolder(_pictures, "Román A4.jpg", "A4");
        _fx.OnPc(@"Originals\Román A4.jpg", "A4 z PC", NasFixture.Later);
        var saved = NasFixture.Later.AddHours(4);
        _fx.OnNas(@"Originals\Román A4.jpg", "upraveno na notebooku", saved);
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Nas);

        foreach (var content in new[] { "A4 z PC", "A4 z PC, další verze", "A4 z PC, poslední verze" })
        {
            _fx.OnPc(@"Originals\Román A4.jpg", content, NasFixture.Later);
            await _fx.SyncAsync();
            Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Nas));
            Assert.Equal(new[] { ChangedElsewhere("Román A4.jpg", saved), Done(0, skipped: 1) }, _fx.TakeLog());
            Assert.Equal(1, _fx.State.Nas.NotCopied);
        }

        File.Delete(_fx.Nas("Originals", "Román A4.jpg"));
        await _fx.SyncAsync();

        Assert.Equal("A4 z PC, poslední verze", OnNas("Román A4.jpg"));
        Assert.Equal(new[] { Copied(1, 0), Done(1) }, _fx.TakeLog());
        Assert.Equal(0, _fx.State.Nas.NotCopied);
    }

    /// <summary>The version from the NAS is the right one: the user copies it over the file on the PC and the copy is adopted.</summary>
    [Fact]
    public async Task ChangedBySomethingElse_CopiedByHandToThePc_IsAdopted()
    {
        _fx.SyncedInFolder(_pictures, "Román A4.jpg", "A4");
        _fx.OnPc(@"Originals\Román A4.jpg", "A4 z PC", NasFixture.Later);
        _fx.OnNas(@"Originals\Román A4.jpg", "upraveno na notebooku", NasFixture.Later.AddHours(4));
        await _fx.SyncAsync();
        _fx.TakeLog();

        File.Copy(_fx.Nas("Originals", "Román A4.jpg"), _fx.Pc("Originals", "Román A4.jpg"), overwrite: true);
        await _fx.SyncAsync();

        Assert.Equal(new[] { "Success: " + Strings.Log_NasUpToDate }, _fx.TakeLog());
        Assert.Equal(NasFixture.Later.AddHours(4), StateOf("Román A4.jpg")!.LastWriteUtc);
        Assert.Equal(0, _fx.State.Nas.NotCopied);
    }

    [Fact]
    public async Task OpenOnNas_IsSkipped_AndCopiedNextTime()
    {
        _fx.SyncedInFolder(_pictures, "Seznam.ods", "v1");
        _fx.OnPc(@"Originals\Seznam.ods", "v2 z PC", NasFixture.Later);
        TempWorkspace.CreateLibreOfficeLock(_fx.Nas("Originals", "Seznam.ods"), "Karel", "NOTEBOOK");

        await _fx.SyncAsync();
        Assert.Equal("v1", OnNas("Seznam.ods"));
        Assert.Equal(new[] { NotCopied("Seznam.ods", Format(Strings.Reason_NasCopyLocked, ".~lock.Seznam.ods#")), Done(0, skipped: 1) }, _fx.TakeLog());

        File.Delete(_fx.Nas("Originals", ".~lock.Seznam.ods#"));
        await _fx.SyncAsync();
        Assert.Equal("v2 z PC", OnNas("Seznam.ods"));
    }

    // ------------------------------------------------------------------ Only on the NAS (6.4)

    /// <summary>Deleted or moved on the PC: the copy stays on the NAS and nobody is bothered with it.</summary>
    [Fact]
    public async Task DeletedOnPc_StaysOnNasWithoutALine()
    {
        _fx.SyncedInFolder(_pictures, "Román A1.jpg", "A1");
        _fx.SyncedInFolder(_pictures, @"Staré\Román A2.jpg", "A2");
        Directory.Delete(_fx.Pc("Originals", "Staré"), recursive: true);
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Nas);

        await _fx.SyncAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Nas));
        Assert.Equal(new[] { "Success: " + Strings.Log_NasUpToDate }, _fx.TakeLog());
        Assert.NotNull(StateOf(@"Staré\Román A2.jpg"));
    }

    /// <summary>A file the application did not copy there: named every time by the button, once by the automatic synchronization.</summary>
    [Fact]
    public async Task OnlyOnNas_IsNamed()
    {
        _fx.SyncedInFolder(_pictures, "Román A1.jpg", "A1");
        _fx.OnNas(@"Originals\Román Z1.jpg", "z notebooku");
        _fx.OnNas(@"Originals\Rýmy\Román Z2.jpg", "z notebooku");
        var line = "Warning: " + Format(Strings.Log_NasOnlyOnNas, "Originals", 2, @"Román Z1.jpg, Rýmy\Román Z2.jpg");

        await _fx.SyncAsync(NasSyncTrigger.Automatic);
        Assert.Equal(new[] { line }, _fx.TakeLog());
        await _fx.SyncAsync(NasSyncTrigger.Automatic);
        Assert.Empty(_fx.TakeLog());
        await _fx.SyncAsync(NasSyncTrigger.AfterOperation);
        Assert.Empty(_fx.TakeLog());
        await _fx.SyncAsync();
        Assert.Equal(new[] { line, Done(0) }, _fx.TakeLog());
        Assert.Equal(0, _fx.State.Nas.NotCopied);
        Assert.Equal("z notebooku", OnNas("Román Z1.jpg"));
    }

    /// <summary>The folder was not downloaded to the PC yet: it stays on the NAS as it is and the button names it as a whole.</summary>
    [Fact]
    public async Task TheFolderIsNotOnPc_StaysOnNas()
    {
        _fx.Synced("Working", Stav, "1.8");
        _fx.OnNas(@"Originals\Román A1.jpg", "A1");
        _fx.OnNas(@"Originals\Román Z1.jpg", "z notebooku");
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Nas);

        await _fx.SyncAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Nas));
        Assert.Equal(new[] { "Info: " + Format(Strings.Log_NasMissingOnPc, "Originals"), Done(0) }, _fx.TakeLog());
    }

    /// <summary>A file that is on neither side loses its record; the ones that are only left out (hidden) keep it.</summary>
    [Fact]
    public async Task TheRecordOfAFileThatIsNowhere_IsRemoved()
    {
        _fx.SyncedInFolder(_pictures, "Román A1.jpg", "A1");
        _fx.SyncedInFolder(_pictures, "Román A2.jpg", "A2");
        _fx.SyncedInFolder(_pictures, "Román A3.jpg", "A3");
        File.Delete(_fx.Pc("Originals", "Román A2.jpg"));
        File.Delete(_fx.Nas("Originals", "Román A2.jpg"));
        File.Delete(_fx.Pc("Originals", "Román A3.jpg"));
        File.SetAttributes(_fx.Nas("Originals", "Román A3.jpg"), FileAttributes.Hidden);

        await _fx.SyncAsync();

        Assert.Equal(new[] { "Román A1.jpg", "Román A3.jpg" }, _fx.State.Nas.Folders[_pictures.Id].Files.Keys.Order(StringComparer.Ordinal));
    }

    // ------------------------------------------------------------------ Nothing is written out of the folder

    /// <summary>
    /// A subfolder that is a link on the NAS may lead anywhere, also out of the root folder: nothing is written there and one
    /// line says it, whatever number of files lies in it on the PC (CLAUDE.md, rule 5).
    /// </summary>
    [Fact]
    public async Task ALinkOnNas_NothingIsWrittenThroughIt()
    {
        _fx.SyncedInFolder(_pictures, "Román A1.jpg", "A1");
        _fx.OnPc(@"Originals\Odkaz\Román B1.jpg", "B1");
        _fx.OnPc(@"Originals\Odkaz\Horní\Román B2.jpg", "B2");
        _fx.OnPc(@"Originals\Román A2.jpg", "A2");

        await _fx.SyncAsync(service: _fx.Service(new LinkingCheckReader(_fx.Nas("Originals"), "Odkaz")));

        Assert.Equal(new[] { @"Originals\Román A1.jpg", @"Originals\Román A2.jpg" }, _fx.FilesOnNas().Keys);
        Assert.False(Directory.Exists(_fx.Nas("Originals", "Odkaz")));
        Assert.Equal(new[] { Copied(1, 0), NotCopied("Odkaz", Strings.Reason_NasItemSkipped), Done(1, skipped: 1) }, _fx.TakeLog());
    }

    [Fact]
    public async Task AHiddenFileOnNas_IsNotOverwritten()
    {
        _fx.OnPc(@"Originals\Román A1.jpg", "A1");
        _fx.OnNas(@"Originals\Román A1.jpg", "skrytý");
        File.SetAttributes(_fx.Nas("Originals", "Román A1.jpg"), FileAttributes.Hidden);

        await _fx.SyncAsync();

        Assert.Equal("skrytý", OnNas("Román A1.jpg"));
        Assert.Equal(new[] { NotCopied("Román A1.jpg", Strings.Reason_NasItemSkipped), Done(0, skipped: 1) }, _fx.TakeLog());
    }

    // ------------------------------------------------------------------ An error in every step, somebody between two steps (5.2)

    public static TheoryData<OperationPoint> Steps => new()
    {
        OperationPoint.NasFolder,
        OperationPoint.NasReadPc,
        OperationPoint.NasPcRead,
        OperationPoint.NasVerify,
        OperationPoint.NasFinalCheck,
        OperationPoint.NasRename,
    };

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AnErrorInAStep_LeavesTheCopyAsItWas_AndTheNextSyncCopiesIt(OperationPoint step)
    {
        _fx.SyncedInFolder(_pictures, "Román A1.jpg", "A1");
        _fx.OnPc(@"Originals\Román A1.jpg", "A1 nově", NasFixture.Later);
        _fx.OnPc(@"Originals\Román A2.jpg", "A2");
        _fx.OnPc(@"Originals\Román A3.jpg", "A3");
        var pc = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc);
        var old = StateOf("Román A1.jpg");
        _fx.OnPoint = (point, path) =>
        {
            if (point == step && !path.Contains("A3", StringComparison.Ordinal))
                throw new IOException("chyba v kroku");
        };

        await _fx.SyncAsync();

        Assert.Equal(new[] { (@"Originals\Román A1.jpg", "A1"), (@"Originals\Román A3.jpg", "A3") }, _fx.FilesOnNas().Select(pair => (pair.Key, pair.Value)));
        Assert.Equal(NasFixture.Earlier, File.GetLastWriteTimeUtc(_fx.Nas("Originals", "Román A1.jpg")));
        Assert.Equal(pc, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc));
        Assert.Same(old, StateOf("Román A1.jpg"));
        Assert.Empty(_fx.TempFilesLeft());
        Assert.Equal(
            new[] { Copied(1, 0), NotCopied("Román A1.jpg", "chyba v kroku", "Error"), NotCopied("Román A2.jpg", "chyba v kroku", "Error"), Done(1, failed: 2) },
            _fx.TakeLog());

        _fx.OnPoint = null;
        await _fx.SyncAsync();

        Assert.Equal(new[] { "A1 nově", "A2", "A3" }, _fx.FilesOnNas().Values);
        Assert.Equal(new[] { Copied(1, 1), Done(2) }, _fx.TakeLog());
    }

    /// <summary>The application ends between the rename and the saved state: the same copies are adopted next time.</summary>
    [Fact]
    public async Task AnEndBeforeTheStateIsSaved_IsAdoptedNextTime()
    {
        _fx.OnPc(@"Originals\Román A1.jpg", "A1");
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.NasState)
                throw new IOException("konec aplikace");
        };
        await _fx.SyncAsync();
        Assert.Null(StateOf("Román A1.jpg"));
        _fx.OnPoint = null;
        _fx.TakeLog();

        await _fx.SyncAsync();

        Assert.Equal(new[] { "Success: " + Strings.Log_NasUpToDate }, _fx.TakeLog());
        Assert.NotNull(StateOf("Román A1.jpg"));
    }

    /// <summary>Between the comparison and the overwrite somebody saves, opens or deletes the copy, or creates a new one.</summary>
    [Theory]
    [InlineData("saved", nameof(Strings.Reason_PcCopyChanged_OnNas))]
    [InlineData("opened", nameof(Strings.Reason_NasCopyLocked))]
    [InlineData("deleted", nameof(Strings.Reason_PcCopyMissing_OnNas))]
    [InlineData("created", nameof(Strings.Reason_AppearedOnPc_OnNas))]
    public async Task SomebodyAtTheCopyOnNas_ItIsNotReplaced(string what, string reasonKey)
    {
        const string name = "Román A1.ods";
        if (what != "created")
            _fx.SyncedInFolder(_pictures, name, "A1");
        _fx.OnPc(@"Originals\" + name, "A1 nově", NasFixture.Later);
        _fx.OnPoint = (point, path) =>
        {
            if (point != OperationPoint.NasFinalCheck)
                return;
            if (what is "saved" or "created")
                TempWorkspace.WriteFile(path, "odjinud", NasFixture.Later);
            else if (what == "opened")
                TempWorkspace.CreateLibreOfficeLock(path, "Karel", "NOTEBOOK");
            else
                File.Delete(path);
        };

        await _fx.SyncAsync();

        var expected = what switch { "saved" or "created" => "odjinud", "opened" => "A1", _ => null };
        Assert.Equal(expected, File.Exists(_fx.Nas("Originals", name)) ? OnNas(name) : null);
        var reason = Format(Strings.ResourceManager.GetString(reasonKey, Strings.Culture)!, $".~lock.{name}#");
        Assert.Equal(new[] { NotCopied(name, reason), Done(0, skipped: 1) }, _fx.TakeLog().TakeLast(2));
        Assert.Empty(_fx.TempFilesLeft());
    }

    // ------------------------------------------------------------------ NAS that does not answer, state, log and progress

    /// <summary>The NAS goes away in the middle of the folder: what was copied has its state saved, the next synchronization copies the rest.</summary>
    [Fact]
    public async Task NasStopsAnswering_TheNextSyncCopiesExactlyTheRest()
    {
        foreach (var number in Enumerable.Range(1, 4))
            _fx.OnPc($@"Originals\Román A{number}.jpg", "A" + number);
        var icons = _fx.AddFolder("Labels");
        _fx.OnPc(@"Labels\Ikona.ico", "ikona");
        var gone = false;
        _fx.OnPoint = (point, path) =>
        {
            if (point != OperationPoint.NasVerify || !path.Contains("A3", StringComparison.Ordinal))
                return;
            gone = true;
            throw new NoProgressException(path, TimeSpan.FromSeconds(30));
        };
        var service = _fx.Service(exists: path => !gone && Directory.Exists(path));

        var result = await _fx.SyncAsync(service: service);

        Assert.Equal(NasSyncOutcome.NasUnavailable, result.Outcome);
        Assert.Equal(new[] { @"Originals\Román A1.jpg", @"Originals\Román A2.jpg" }, _fx.FilesOnNas().Keys);
        Assert.Equal(new[] { "Román A1.jpg", "Román A2.jpg" }, _fx.State.Nas.Folders[_pictures.Id].Files.Keys);
        Assert.Equal(
            new[] { Copied(2, 0), "Warning: " + Format(Strings.Log_NasStoppedAnswering, ReachabilityCache.RootOf(_fx.Group.NasRoot)), Done(2) },
            _fx.TakeLog().TakeLast(3));
        Assert.Null(_fx.State.Nas.FindFolder(icons.Id, _fx.Nas("Labels")));

        gone = false;
        _fx.OnPoint = null;
        _fx.Points.Clear();
        await _fx.SyncAsync(service: service);

        Assert.Equal(
            new[] { _fx.Nas("Originals", "Román A3.jpg"), _fx.Nas("Originals", "Román A4.jpg"), _fx.Nas("Labels", "Ikona.ico") },
            _fx.Points.Where(point => point.Point == OperationPoint.NasRename).Select(point => point.Path));
    }

    /// <summary>Hundreds of small files: state.json is saved at most every 2 s and at the end.</summary>
    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 4)]
    public async Task TheStateIsSavedInBatches(int secondsPerFile, int saves)
    {
        foreach (var number in Enumerable.Range(1, 5))
            _fx.OnPc($@"Originals\Román A{number}.jpg", "A" + number);
        var clock = new ManualClock(new DateTimeOffset(NasFixture.Later));
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.NasRename)
                clock.Advance(TimeSpan.FromSeconds(secondsPerFile));
        };

        await _fx.SyncAsync(service: _fx.Service(clock: clock));

        Assert.Equal(saves, _fx.Saves);
        Assert.Equal(5, _fx.State.Nas.Folders[_pictures.Id].Files.Count);
    }

    /// <summary>The window shows ten files that were not copied and the number of the others; log.txt has them all.</summary>
    [Fact]
    public async Task ManyProblems_TenAreInTheWindow_AndTheAutomaticSyncShowsThemOnce()
    {
        foreach (var number in Enumerable.Range(10, 13))
        {
            _fx.OnPc($@"Originals\Román {number}.jpg", "z PC");
            _fx.OnNas($@"Originals\Román {number}.jpg", "odjinud");
        }
        var more = "Warning: " + Format(Strings.Log_FolderMore, "Originals", 3);

        await _fx.SyncAsync(NasSyncTrigger.Automatic);
        var lines = _fx.TakeLog();
        Assert.Equal(11, lines.Count);
        Assert.Equal(ChangedElsewhere("Román 19.jpg", NasFixture.Earlier), lines[9]);
        Assert.Equal(more, lines[10]);
        Assert.Contains(ChangedElsewhere("Román 22.jpg", NasFixture.Earlier)["Warning: ".Length..], LogFile, StringComparison.Ordinal);

        await _fx.SyncAsync(NasSyncTrigger.Automatic);
        Assert.Empty(_fx.TakeLog());

        var result = await _fx.SyncAsync();
        Assert.Equal(12, _fx.TakeLog().Count);
        Assert.Equal(13, result.Summary.Skipped);
        Assert.Equal(13, _fx.State.Nas.NotCopied);
    }

    [Fact]
    public async Task Progress_CountsTheFilesOfEachFolder()
    {
        _fx.AddFolder("Labels");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPc(@"Originals\Román A1.jpg", "A1");
        _fx.OnPc(@"Originals\Román A2.jpg", "A2");
        _fx.OnBoth(@"Originals\Román A3.jpg", "převezme se");
        _fx.OnPc(@"Labels\Ikona.ico", "ikona");
        var reports = new List<NasSyncProgress>();

        await _fx.Service().SyncAsync(_fx.Settings, _fx.State, _fx.Drives, _fx.Log, _fx.SaveState, NasSyncTrigger.Manual, new DirectProgress<NasSyncProgress>(reports.Add), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(
            new[]
            {
                new NasSyncProgress(NasSyncPhase.Copying, 1, 1),
                new NasSyncProgress(NasSyncPhase.Copying, 1, 2, "Originals"), new NasSyncProgress(NasSyncPhase.Copying, 2, 2, "Originals"),
                new NasSyncProgress(NasSyncPhase.Copying, 1, 1, "Labels"),
            },
            reports.Where(report => report.Phase == NasSyncPhase.Copying));
    }

    /// <summary>A folder that cannot be read is one line and counts as one; the other folders are copied.</summary>
    [Fact]
    public async Task AFolderThatCannotBeRead_CountsOnce()
    {
        _fx.AddFolder("Labels");
        _fx.OnPc(@"Originals\Román A1.jpg", "A1");
        _fx.OnPc(@"Originals\Román A2.jpg", "A2");
        _fx.OnPc(@"Labels\Ikona.ico", "ikona");
        using var reader = new HangingCheckReader();
        reader.Fail(_fx.Pc("Originals"), new UnauthorizedAccessException("přístup odepřen"));

        await _fx.SyncAsync(service: _fx.Service(reader));

        Assert.Equal(new[] { @"Labels\Ikona.ico" }, _fx.FilesOnNas().Keys);
        Assert.Contains(NotCopied(_fx.Pc("Originals"), "přístup odepřen", "Error"), _fx.TakeLog());
        Assert.Equal(1, _fx.State.Nas.NotCopied);
    }
}
