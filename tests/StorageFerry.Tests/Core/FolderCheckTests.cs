// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Diagnostics;
using System.Text.Json;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The check of the managed folders (docs/rozbor_m3b.md, 4 and 5): the states of the files and of the folder, the details,
/// locks, the check on the PC only, unavailable and missing folders, and what the check reads. Server, PC and NAS are
/// folders of a <see cref="TempWorkspace"/>.
/// </summary>
public sealed class FolderCheckTests : IDisposable
{
    private readonly FolderFixture _fx = new();
    private readonly HangingPaths _hanging = new();

    public void Dispose()
    {
        _hanging.Dispose();
        _fx.Dispose();
    }

    private static FolderFileResult File(FolderCheckResult result, string relativePath) =>
        Assert.Single(result.Files, file => string.Equals(file.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>The folder Originals of docs/rozbor_m3b.md, 19.1.</summary>
    private void CreatePictures()
    {
        var newer = FolderFixture.Earlier.AddHours(2);
        _fx.Synced("Román A1.jpg", "A1 v1");
        _fx.Synced("Román A2.jpg", "A2 v1");
        _fx.OnServer("Román A2.jpg", "A2 v2 ze serveru", newer);
        _fx.Synced("Román A3.jpg", "A3 v1");
        _fx.OnPc("Román A3.jpg", "A3 v2 z PC", newer);
        _fx.Synced("Román A4.jpg", "A4 v1");
        _fx.OnServer("Román A4.jpg", "A4 v2 ze serveru", newer);
        _fx.OnPc("Román A4.jpg", "A4 jiná v2 z PC s jinou velikostí", newer.AddMinutes(5));
        _fx.Synced("Román A5.jpg", "A5 v1");
        _fx.OnServer("Román A5.jpg", "A5 v2 srovnaná", newer);
        _fx.OnPc("Román A5.jpg", "A5 v2 srovnaná", newer);
        _fx.OnServer("Román B1.jpg", "B1");
        _fx.OnServer(Path.Combine("Sklep 2027", "Román D1.jpg"), "D1");
        _fx.OnPc("Román B2.jpg", "B2");
        _fx.Synced("Román C1.jpg", "C1");
        System.IO.File.Delete(_fx.ServerFile("Román C1.jpg"));
        _fx.Synced("Román C2.jpg", "C2");
        System.IO.File.Delete(_fx.PcFile("Román C2.jpg"));
        _fx.OnServer("Román E1.jpg", "E1 stejný");
        _fx.OnPc("Román E1.jpg", "E1 stejný");
        _fx.OnServer("Román E2.jpg", "E2 stejný");
        _fx.OnPc("Román E2.jpg", "E2 stejný", newer);
        _fx.OnServer("Román E3.jpg", "E3 ze serveru");
        _fx.OnPc("Román E3.jpg", "E3 jiný obsah z PC");
        foreach (var path in new[] { _fx.OnServer("Thumbs.db", "náhledy"), _fx.OnPc("Thumbs.db", "náhledy") })
            System.IO.File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.System);
        foreach (var path in new[] { _fx.OnServer("desktop.ini", "[.ShellClassInfo]"), _fx.OnPc("desktop.ini", "[.ShellClassInfo]") })
            System.IO.File.SetAttributes(path, FileAttributes.Hidden);
        _fx.OnPc("Román A1.jpg.sf-0a1b2c3d.tmp", "rozepsaný", DateTime.UtcNow.AddHours(-2));
    }

    // ---------- Originals (19.1) ----------

    [Fact]
    public async Task Originals_AfterCheckServer_EveryFileHasItsState()
    {
        CreatePictures();

        var round = await _fx.Service().CheckAsync([], _fx.Folders, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        var result = Assert.Single(round.Folders);
        Assert.Equal(ManagedFolderState.Conflict, result.State);
        Assert.Equal(FileStatusKind.Error, result.Kind);
        Assert.True(result.ServerChecked);
        Assert.Equal(13, result.Files.Count);
        Assert.Equal(3, result.Skipped);
        Assert.Empty(result.Links);
        var expected = new Dictionary<string, FolderFileState>
        {
            ["Román A1.jpg"] = FolderFileState.Unchanged,
            ["Román A2.jpg"] = FolderFileState.ChangedOnServer,
            ["Román A3.jpg"] = FolderFileState.ChangedOnPc,
            ["Román A4.jpg"] = FolderFileState.Conflict,
            ["Román A5.jpg"] = FolderFileState.Unchanged,
            ["Román B1.jpg"] = FolderFileState.NewOnServer,
            ["Sklep 2027\\Román D1.jpg"] = FolderFileState.NewOnServer,
            ["Román B2.jpg"] = FolderFileState.NewOnPc,
            ["Román C1.jpg"] = FolderFileState.DeletedOnServer,
            ["Román C2.jpg"] = FolderFileState.DeletedOnPc,
            ["Román E1.jpg"] = FolderFileState.Unchanged,
            ["Román E2.jpg"] = FolderFileState.NotCompared,
            ["Román E3.jpg"] = FolderFileState.Conflict,
        };
        Assert.Equal(expected.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase), result.Files.Select(file => KeyValuePair.Create(file.RelativePath, file.State)));
        Assert.Equal(4, result.Count(FolderFileState.NewOnServer, FolderFileState.ChangedOnServer, FolderFileState.NotCompared));
        Assert.Equal(2, result.Count(FolderFileState.NewOnPc, FolderFileState.ChangedOnPc));

        // The old temporary file of an interrupted operation is reported as in M3 (never deleted).
        var leftover = Assert.Single(round.LeftoverTemps);
        Assert.Equal(_fx.PcFolder, leftover.Folder);
        Assert.Equal(["Román A1.jpg.sf-0a1b2c3d.tmp"], leftover.Files);
    }

    [Fact]
    public async Task Originals_DetailsSayWhatHappensAndWhy()
    {
        CreatePictures();

        var result = await _fx.CheckAsync();

        Assert.Equal(Strings.FolderFile_Unchanged, File(result, "Román A1.jpg").Detail);
        Assert.Equal(Strings.FolderFile_ChangedOnServer, File(result, "Román A2.jpg").Detail);
        Assert.Equal(Strings.FolderFile_ChangedOnPc, File(result, "Román A3.jpg").Detail);
        Assert.Equal(Strings.FolderFile_Conflict, File(result, "Román A4.jpg").Detail);
        Assert.Equal(Strings.FolderFile_UnchangedNoBaseline, File(result, "Román A5.jpg").Detail);
        Assert.Equal(Strings.FolderFile_NewOnServer, File(result, "Román B1.jpg").Detail);
        Assert.Equal(Strings.FolderFile_NewOnPc, File(result, "Román B2.jpg").Detail);
        Assert.Equal(Strings.FolderFile_DeletedOnServer, File(result, "Román C1.jpg").Detail);
        Assert.Equal(Strings.FolderFile_DeletedOnPc, File(result, "Román C2.jpg").Detail);
        Assert.Equal(Strings.FolderFile_UnchangedNoBaseline, File(result, "Román E1.jpg").Detail);
        Assert.Equal(Strings.FolderFile_NotCompared, File(result, "Román E2.jpg").Detail);
        Assert.Equal(Strings.FolderFile_ConflictNoBaseline, File(result, "Román E3.jpg").Detail);

        var e1 = File(result, "Román E1.jpg");
        Assert.False(e1.HasBaseline);
        Assert.True(e1.NeedsBaseline);
        Assert.True(File(result, "Román A5.jpg").NeedsBaseline);
        Assert.False(File(result, "Román A1.jpg").NeedsBaseline);
        var b1 = File(result, "Román B1.jpg");
        Assert.NotNull(b1.Server);
        Assert.Null(b1.Pc);
        Assert.Equal(System.IO.File.GetLastWriteTimeUtc(_fx.ServerFile("Román B1.jpg")), b1.Server.LastWriteTimeUtc);
    }

    [Fact]
    public async Task Originals_CheckAfterStart_CountsTheChangesOnThePcWithoutTheServer()
    {
        CreatePictures();
        using var reader = new HangingCheckReader();
        var probed = new List<string>();

        var result = await _fx.CheckLocalAsync(_fx.Service(reader, exists: path => { lock (probed) probed.Add(path); return Directory.Exists(path); }));

        Assert.Equal(ManagedFolderState.ModifiedNotChecked, result.State);
        Assert.Equal(FileStatusKind.Info, result.Kind);
        Assert.False(result.ServerChecked);
        Assert.Equal(4, result.Count(FolderFileState.NewOnPc));
        Assert.Equal(3, result.Count(FolderFileState.ChangedOnPc));
        Assert.Equal(1, result.Count(FolderFileState.DeletedOnPc));
        Assert.Equal(FolderFileState.NotChecked, File(result, "Román A1.jpg").State);
        Assert.Equal(FolderFileState.NotChecked, File(result, "Román C1.jpg").State);
        Assert.All(result.Files, file => Assert.Empty(file.Detail));
        Assert.All(result.Files, file => Assert.Null(file.Server));
        Assert.Equal(3, result.Skipped);
        Assert.DoesNotContain(probed, path => path.StartsWith(_fx.Ws.Server, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(reader.Read, path => path.StartsWith(_fx.Ws.Server, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CheckAfterStart_NothingChanged_IsNotChecked()
    {
        _fx.Synced("Román A1.jpg", "A1");
        _fx.Synced(Path.Combine("Sklep 2027", "Román D1.jpg"), "D1");

        var result = await _fx.CheckLocalAsync();

        Assert.Equal(ManagedFolderState.NotChecked, result.State);
        Assert.Equal(FileStatusKind.Neutral, result.Kind);
        Assert.All(result.Files, file => Assert.Equal(FolderFileState.NotChecked, file.State));
    }

    // ---------- Nabídky (19.1) and locks ----------

    [Fact]
    public async Task Objednavky_LockOfAColleague_IsInUseAndKeepsTheComparison()
    {
        var newer = FolderFixture.Earlier.AddHours(1);
        _fx.Synced(Path.Combine("Pohádky", "Nabídka 2026-031.pdf"), "031");
        _fx.Synced(Path.Combine("Pohádky", "Nabídka 2026-033.pdf"), "033 v1");
        _fx.OnPc(Path.Combine("Pohádky", "Nabídka 2026-033.pdf"), "033 v2 z PC", newer);
        _fx.Synced(Path.Combine("SKLEP", "Nabídka 2026-040.pdf"), "040");
        _fx.OnServer(Path.Combine("SKLEP", "2027", "Nabídka 2027-001.pdf"), "2027-001");
        _fx.OnPc(Path.Combine("Rýmy", "Nová", "Nabídka R-12.pdf"), "R-12");
        _fx.Synced("Souhrn nabídek.ods", "souhrn v1");
        _fx.OnPc("Souhrn nabídek.ods", "souhrn v2 z PC", newer);
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile("Souhrn nabídek.ods"), "Jana Dvořáková", "PC-SKLEP", DateTime.Now.AddMinutes(-30));

        var result = await _fx.CheckAsync();

        Assert.Equal(ManagedFolderState.DownloadAndUpload, result.State);
        Assert.Equal(6, result.Files.Count);
        var souhrn = File(result, "Souhrn nabídek.ods");
        Assert.Equal(FolderFileState.Locked, souhrn.State);
        Assert.Equal(FolderFileState.ChangedOnPc, souhrn.Comparison);
        Assert.Equal(FileStatusKind.Error, souhrn.Kind);
        Assert.Equal("Jana Dvořáková", souhrn.ServerLock?.User);
        Assert.Null(souhrn.PcLock);
        Assert.Equal(
            string.Join(" ", TextFormat.Format(Strings.Check_ServerLocked, souhrn.ServerLock!.Describe()), Strings.FolderFile_ChangedOnPc),
            souhrn.Detail);
        Assert.Equal(1, result.Count(FolderFileState.NewOnServer, FolderFileState.ChangedOnServer, FolderFileState.NotCompared));
        Assert.Equal(2, result.Count(FolderFileState.NewOnPc, FolderFileState.ChangedOnPc));
        Assert.Equal(1, result.Count(FolderFileState.Locked));

        // The lock itself is skipped (4.3): it is neither a file of the folder nor transferred.
        Assert.Equal(1, result.Skipped);
        Assert.DoesNotContain(result.Files, file => LockDetector.IsLockFileName(Path.GetFileName(file.RelativePath)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LockOnThePc_IsInUseWithWhoHasItOpen(bool temporaryMode)
    {
        _fx.Settings.WorkingFoldersOnNas = temporaryMode;
        _fx.Synced("Souhrn nabídek.xlsx", "souhrn");
        TempWorkspace.CreateOfficeOwnerFile(_fx.PcFile("Souhrn nabídek.xlsx"), "Kája Dvořáček");

        var result = await _fx.CheckAsync();

        Assert.Equal(ManagedFolderState.Unchanged, result.State);
        var file = Assert.Single(result.Files);
        Assert.Equal(FolderFileState.Locked, file.State);
        Assert.Equal(FolderFileState.Unchanged, file.Comparison);
        Assert.NotNull(file.PcLock);
        var inUse = temporaryMode ? Strings.FolderFile_InUseOnPc_OnNas : Strings.FolderFile_InUseOnPc;
        var unchanged = temporaryMode ? Strings.FolderFile_Unchanged_OnNas : Strings.FolderFile_Unchanged;
        Assert.StartsWith(TextFormat.Format(inUse, file.PcLock.Describe()), file.Detail, StringComparison.Ordinal);
        Assert.EndsWith(unchanged, file.Detail, StringComparison.Ordinal);
        Assert.Equal(1, result.Skipped);
    }

    // ---------- What the check reads (4.2) ----------

    [Fact]
    public async Task CheckServer_ReadsNoContentOnTheServerAndHashesOnlyChangedCopies()
    {
        _fx.Synced("Román A1.jpg", "A1");
        _fx.Synced("Román A2.jpg", "A2");
        _fx.OnServer("Román A2.jpg", "A2 v2 ze serveru", FolderFixture.Earlier.AddHours(1));
        _fx.Synced("Román A3.jpg", "A3");
        _fx.OnPc("Román A3.jpg", "A3 v2 z PC", FolderFixture.Earlier.AddHours(1));
        _fx.Synced("Román A4.jpg", "A4");
        System.IO.File.SetLastWriteTimeUtc(_fx.PcFile("Román A4.jpg"), FolderFixture.Earlier.AddHours(1));
        using var reader = new HangingCheckReader();

        var result = await _fx.CheckAsync(_fx.Service(reader));

        Assert.Equal(FolderFileState.ChangedOnServer, File(result, "Román A2.jpg").State);
        Assert.Equal(FolderFileState.ChangedOnPc, File(result, "Román A3.jpg").State);
        Assert.Equal(FolderFileState.Unchanged, File(result, "Román A4.jpg").State);
        Assert.True(File(result, "Román A4.jpg").NeedsBaseline);
        Assert.Equal(2, reader.Hashes);
        Assert.Equal([_fx.ServerFolder], reader.Read.Where(path => path.StartsWith(_fx.Ws.Server, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task EachFolderOfTheTree_IsListedOnce()
    {
        _fx.Synced(Path.Combine("A", "B", "C", "Soubor.pdf"), "obsah");
        _fx.OnServer(Path.Combine("A", "Jiný.pdf"), "jiný");
        using var reader = new HangingCheckReader();

        var result = await _fx.CheckAsync(_fx.Service(reader));

        Assert.Equal(2, result.Files.Count);
        var listings = reader.Read.ToList();
        Assert.Equal(listings.Count, listings.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(8, listings.Count);
    }

    // ---------- Unavailable and missing (5.2, rows 1–3) ----------

    [Fact]
    public async Task ServerDoesNotAnswer_IsServerUnavailableWithinTheLimit()
    {
        _fx.Synced("Román A1.jpg", "A1");
        var service = _fx.Service(exists: _hanging.Under(_fx.Ws.Server), probeTimeout: TimeSpan.FromMilliseconds(200));
        var stopwatch = Stopwatch.StartNew();

        var round = await service.CheckAsync([], _fx.Folders, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        stopwatch.Stop();
        var result = Assert.Single(round.Folders);
        Assert.Equal(ManagedFolderState.ServerUnavailable, result.State);
        Assert.Equal(FileStatusKind.Error, result.Kind);
        Assert.Equal(TextFormat.Format(Strings.Check_ServerUnavailable, 1), result.Detail);
        Assert.False(result.ServerChecked);
        Assert.Empty(result.Files);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"The check waited {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task ListingStopsAnswering_TheWholeFolderIsUnavailableAndOtherFoldersDoNotWait()
    {
        _fx.Synced("Román A1.jpg", "A1");
        _fx.Synced(Path.Combine("Sklep 2027", "Román D1.jpg"), "D1");
        var icons = _fx.AddFolder("Labels");
        TempWorkspace.WriteFile(Path.Combine(_fx.Group.ServerRoot, "Labels", "Ikona.png"), "ikona");
        using var reader = new HangingCheckReader();
        reader.HangUnder(Path.Combine(_fx.ServerFolder, "Sklep 2027"));
        var service = _fx.Service(reader, readTimeout: TimeSpan.FromMilliseconds(300));
        var stopwatch = Stopwatch.StartNew();

        var round = await service.CheckAsync([], _fx.Folders, _fx.State, cancellationToken: TestContext.Current.CancellationToken);

        stopwatch.Stop();
        Assert.Equal(2, round.Folders.Count);
        Assert.All(round.Folders, result =>
        {
            Assert.Equal(ManagedFolderState.ServerUnavailable, result.State);
            Assert.Empty(result.Files);
        });
        Assert.Equal(TextFormat.Format(Strings.Check_StoppedAnswering, _fx.ServerFolder, 1), round.Folders[0].Detail);
        Assert.Equal(TextFormat.Format(Strings.Check_StoppedAnswering, Path.Combine(_fx.Group.ServerRoot, icons.Name), 1), round.Folders[1].Detail);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(300 * 3), $"The check waited {stopwatch.Elapsed}.");
        var root = Assert.Single(round.UnavailableRoots);
        Assert.True(root.StoppedAnswering);
        Assert.Equal(RootPlace.Server, root.Place);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkingFoldersDoNotAnswer_IsUnavailable(bool temporaryMode)
    {
        _fx.Settings.WorkingFoldersOnNas = temporaryMode;
        _fx.Synced("Román A1.jpg", "A1");
        var service = _fx.Service(exists: _hanging.Under(_fx.Ws.Pc), probeTimeout: TimeSpan.FromMilliseconds(200));

        var result = await _fx.CheckAsync(service);

        Assert.Equal(ManagedFolderState.WorkingFoldersUnavailable, result.State);
        var expected = temporaryMode ? Strings.Check_WorkingFoldersUnavailable_Nas : Strings.Check_WorkingFoldersUnavailable_Disk;
        Assert.Equal(TextFormat.Format(expected, _fx.Group.PcRoot, 1), result.Detail);
    }

    [Fact]
    public async Task MainFolderMissingOnTheServer_IsMissingAndNothingIsCreated()
    {
        _fx.OnPc("Román A1.jpg", "A1");
        Directory.Delete(_fx.Group.ServerRoot, recursive: true);

        var result = await _fx.CheckAsync();

        Assert.Equal(ManagedFolderState.ServerFolderMissing, result.State);
        Assert.Equal(FileStatusKind.Warning, result.Kind);
        Assert.Equal(TextFormat.Format(Strings.Check_ServerMainFolderMissing, _fx.Group.ServerRoot), result.Detail);
        Assert.False(Directory.Exists(_fx.Group.ServerRoot));
    }

    [Fact]
    public async Task ManagedFolderMissingOnTheServer_IsMissingAndNothingIsCreated()
    {
        _fx.OnPc("Román A1.jpg", "A1");
        Directory.Delete(_fx.ServerFolder, recursive: true);

        var result = await _fx.CheckAsync();

        Assert.Equal(ManagedFolderState.ServerFolderMissing, result.State);
        Assert.Equal(TextFormat.Format(Strings.Check_ManagedFolderMissing, "Originals"), result.Detail);
        Assert.Empty(result.Files);
        Assert.False(Directory.Exists(_fx.ServerFolder));
    }

    [Fact]
    public async Task FolderMissingOnThePc_EverythingIsNewOnTheServerAndNothingIsCreated()
    {
        _fx.OnServer("Román A1.jpg", "A1");
        _fx.OnServer(Path.Combine("Sklep 2027", "Román D1.jpg"), "D1");

        var result = await _fx.CheckAsync();

        Assert.Equal(ManagedFolderState.ToDownload, result.State);
        Assert.All(result.Files, file => Assert.Equal(FolderFileState.NewOnServer, file.State));
        Assert.Equal(2, result.Files.Count);
        Assert.False(Directory.Exists(_fx.PcFolder));
        Assert.False(Directory.Exists(_fx.Group.PcRoot));
    }

    [Fact]
    public async Task ListingFails_IsErrorWithTheReason()
    {
        _fx.OnServer("Román A1.jpg", "A1");
        using var reader = new HangingCheckReader();
        reader.Fail(_fx.ServerFolder, new UnauthorizedAccessException("Přístup odepřen."));

        var result = await _fx.CheckAsync(_fx.Service(reader));

        Assert.Equal(ManagedFolderState.Error, result.State);
        Assert.Equal(FileStatusKind.Error, result.Kind);
        Assert.Equal(TextFormat.Format(Strings.Check_Error, "Přístup odepřen."), result.Detail);
        Assert.Equal("Přístup odepřen.", result.ErrorMessage);
        Assert.Empty(result.Files);
    }

    [Fact]
    public async Task HashFails_TheFileIsAnErrorAndTheFolderKeepsItsSummary()
    {
        _fx.Synced("Román A1.jpg", "A1");
        _fx.Synced("Román A3.jpg", "A3");
        _fx.OnPc("Román A3.jpg", "A3 v2 z PC", FolderFixture.Earlier.AddHours(1));
        using var reader = new HangingCheckReader();
        reader.Fail(_fx.PcFile("Román A3.jpg"), new IOException("Soubor je poškozený."));

        var result = await _fx.CheckAsync(_fx.Service(reader));

        Assert.Equal(ManagedFolderState.Unchanged, result.State);
        var a3 = File(result, "Román A3.jpg");
        Assert.Equal(FolderFileState.Error, a3.State);
        Assert.Equal(TextFormat.Format(Strings.Check_Error, "Soubor je poškozený."), a3.Detail);
        Assert.Equal("Soubor je poškozený.", a3.ErrorMessage);
        Assert.Equal(1, result.Count(FolderFileState.Error));
    }

    [Fact]
    public async Task InvalidName_IsAnErrorWithoutAnyRead()
    {
        _fx.Folder.Name = "..";
        using var reader = new HangingCheckReader();

        var result = await _fx.CheckAsync(_fx.Service(reader));

        Assert.Equal(ManagedFolderState.Error, result.State);
        Assert.Equal(Strings.Check_FoldersInvalid, result.Detail);
        Assert.Empty(reader.Read);
    }

    // ---------- Other rows of 4.4 ----------

    [Fact]
    public async Task DeletedOnThePcAndChangedOnTheServer_DetailsSayBoth()
    {
        _fx.Synced("Román A4.jpg", "A4");
        _fx.OnServer("Román A4.jpg", "A4 v2 ze serveru", FolderFixture.Earlier.AddHours(1));
        System.IO.File.Delete(_fx.PcFile("Román A4.jpg"));

        var result = await _fx.CheckAsync();

        var file = Assert.Single(result.Files);
        Assert.Equal(FolderFileState.DeletedOnPc, file.State);
        Assert.True(file.ChangedOnOtherSide);
        Assert.Equal(string.Join(" ", Strings.FolderFile_DeletedOnPc, Strings.FolderFile_ChangedOnOtherSide), file.Detail);
        Assert.Equal(ManagedFolderState.Deleted, result.State);
    }

    [Fact]
    public async Task BaselineWithoutTheFileOnEitherSide_IsNotShown()
    {
        _fx.Synced("Román A1.jpg", "A1");
        _fx.Synced("Román Z9.jpg", "Z9");
        System.IO.File.Delete(_fx.ServerFile("Román Z9.jpg"));
        System.IO.File.Delete(_fx.PcFile("Román Z9.jpg"));

        var result = await _fx.CheckAsync();
        var local = await _fx.CheckLocalAsync();

        Assert.Equal("Román A1.jpg", Assert.Single(result.Files).RelativePath);
        Assert.Equal(ManagedFolderState.Unchanged, result.State);
        Assert.Contains(local.Files, file => file.RelativePath == "Román Z9.jpg" && file.State == FolderFileState.DeletedOnPc);
    }

    [Fact]
    public async Task RelativePaths_IgnoreCase()
    {
        _fx.Synced(Path.Combine("Sklep 2027", "Román D1.jpg"), "D1");
        Directory.Move(Path.Combine(_fx.PcFolder, "Sklep 2027"), Path.Combine(_fx.PcFolder, "sklep 2027 tmp"));
        Directory.Move(Path.Combine(_fx.PcFolder, "sklep 2027 tmp"), Path.Combine(_fx.PcFolder, "SKLEP 2027"));

        var result = await _fx.CheckAsync();

        var file = Assert.Single(result.Files);
        Assert.Equal(FolderFileState.Unchanged, file.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TemporaryMode_DetailsSayNas(bool temporaryMode)
    {
        _fx.Settings.WorkingFoldersOnNas = temporaryMode;
        _fx.OnPc("Román B2.jpg", "B2");
        _fx.OnServer("Román B1.jpg", "B1");

        var result = await _fx.CheckAsync();

        Assert.Equal(temporaryMode ? Strings.FolderFile_NewOnPc_OnNas : Strings.FolderFile_NewOnPc, File(result, "Román B2.jpg").Detail);
        Assert.Equal(temporaryMode ? Strings.FolderFile_NewOnServer_OnNas : Strings.FolderFile_NewOnServer, File(result, "Román B1.jpg").Detail);
    }

    [Fact]
    public async Task Link_IsNotFollowedAndIsReported()
    {
        _fx.Synced("Román A1.jpg", "A1");
        var reader = new LinkingCheckReader(_fx.PcFolder, "Zástupce na plochu");

        var result = await _fx.CheckAsync(_fx.Service(reader));

        Assert.Equal(ManagedFolderState.Unchanged, result.State);
        Assert.Equal([Path.Combine(_fx.PcFolder, "Zástupce na plochu")], result.Links);
        Assert.Equal(1, result.Skipped);
    }

    // ---------- The round ----------

    [Fact]
    public async Task Progress_CountsTheFilesAndThenEachFolderAsOneItem()
    {
        using var files = new CheckFixture("Seznam.ods");
        _fx.Synced("Román A1.jpg", "A1");
        _fx.AddFolder("Labels");
        var reports = new List<int>();
        var progress = new SyncProgress(reports.Add);

        var round = await _fx.Service().CheckAsync(files.Items, _fx.Folders, _fx.State, progress, TestContext.Current.CancellationToken);

        Assert.Single(round.Results);
        Assert.Equal(2, round.Folders.Count);
        Assert.Equal([1, 2, 3], reports);
    }

    [Fact]
    public async Task Check_ChangesNeitherTheStateNorTheFolders()
    {
        CreatePictures();
        var state = JsonSerializer.Serialize(_fx.State);
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Server, _fx.Ws.Pc, _fx.Ws.Nas);

        await _fx.CheckLocalAsync();
        await _fx.CheckAsync();

        Assert.Equal(state, JsonSerializer.Serialize(_fx.State));
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Server, _fx.Ws.Pc, _fx.Ws.Nas));
    }

    [Fact]
    public async Task ProbeFolderForOpening_SaysWhetherTheFolderExists()
    {
        var service = _fx.Service();

        Assert.Equal(DirectoryState.Exists, await service.ProbeFolderForOpeningAsync(_fx.ServerFolder));
        Assert.Equal(DirectoryState.Missing, await service.ProbeFolderForOpeningAsync(_fx.PcFolder));
        Assert.False(Directory.Exists(_fx.PcFolder));
    }

    [Fact]
    public async Task ProbeFolderForOpening_FolderThatHangs_IsUnavailableWithinTheLimit()
    {
        var service = _fx.Service(exists: _hanging.Under(_fx.Ws.Server), probeTimeout: TimeSpan.FromMilliseconds(200));

        Assert.Equal(DirectoryState.Unavailable, await service.ProbeFolderForOpeningAsync(_fx.ServerFolder));
    }

    private sealed class SyncProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
