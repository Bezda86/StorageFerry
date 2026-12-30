// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The script of the test states (tools/zkusebni_stavy.ps1, docs/rozbor_m2.md 15.1, docs/rozbor_m3b.md 19.1) runs into a
/// temporary folder and its data give every status of the files and of the managed folders. The unreachable server and
/// NAS are UNC paths: here they "do not answer" without any network.
/// </summary>
public sealed class ScenarioScriptTests : ScenarioScript
{
    private async Task<Dictionary<string, FileState>> CheckAsync()
    {
        var (settings, state) = Load();
        var round = await WithoutNetwork().CheckAsync(CheckItem.ActiveFiles(settings), state, cancellationToken: TestContext.Current.CancellationToken);
        return round.Results.ToDictionary(result => result.File.FileName, result => result.State);
    }

    private static string Join(params string[] parts) => Path.Combine(parts);

    private static List<string> Paths(IEnumerable<string> relativePaths) => relativePaths.Order(StringComparer.Ordinal).ToList();

    private static string Details(params string[] parts) => string.Join(" · ", parts);

    [Fact]
    public async Task Script_GivesEveryStatus()
    {
        var (exitCode, output) = RunScript("-Slozka", Target);

        Assert.True(exitCode == 0, output);
        var states = await CheckAsync();
        Assert.Equal(FileState.Ok, states["Seznam nářadí.ods"]);
        Assert.Equal(FileState.ModifiedOnPc, states["Stav sklepu nářadí.ods"]);
        Assert.Equal(FileState.ChangedOnServer, states["Měsíční přehled 2026-11.ods"]);
        Assert.Equal(FileState.Conflict, states["Ceník dodavatele.xlsx"]);
        Assert.Equal(FileState.Locked, states["Evidence klíčů.xlsx"]);
        Assert.Equal(FileState.Ok, states["Seznam nářadí - záznam změn.txt"]);
        Assert.Equal(FileState.NotDownloaded, states["Nabídky materiálu.ods"]);
        Assert.Equal(FileState.NewOnPc, states["Štítek románu.lbx"]);
        Assert.Equal(FileState.ServerFileMissing, states["Ceník květin.ods"]);
        Assert.Equal(FileState.PcFileMissing, states["Instrukce 2026.ods"]);
        Assert.Equal(FileState.ServerUnavailable, states["Docházka.ods"]);
        Assert.Equal(FileState.ModifiedOnPc, states["Nářadí.ods"]);
        Assert.Equal(FileState.ServerFileMissing, states["Revize 2026.ods"]);
        Assert.Equal(13, states.Count);
    }

    /// <summary>The data of M3 (docs/rozbor_m3.md, 18.1): the download and the upload with the default choice do what the script says.</summary>
    [Fact]
    public async Task Script_DownloadAndUpload_DoWhatTheScriptSays()
    {
        var (exitCode, output) = RunScript("-Slozka", Target);
        Assert.True(exitCode == 0, output);

        var store = new AppDataStore(Path.Combine(Target, "data"));
        var settings = store.LoadSettings(out _);
        var state = store.LoadState(out _);
        var log = new AppLog(null);
        var messages = new List<string>();
        log.EntryAdded += (_, entry) => messages.Add(entry.Message);
        var service = OperationService();
        var items = CheckItem.ActiveFiles(settings);
        var token = TestContext.Current.CancellationToken;
        var sklep = Path.Combine(Target, "prace", "UKÁZKA 1");
        var lastYear = (DateTime.Now.Year - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

        var download = await service.PlanDownloadAsync(items, state, cancellationToken: token);
        var chosen = download.Items.Where(item => item.SelectedByDefault).ToList();
        Assert.Equal(new[] { "Měsíční přehled 2026-11.ods", "Instrukce 2026.ods" }, chosen.Select(item => item.Item.FileName));
        Assert.False(download.Items.Single(item => item.Item.FileName == "Revize 2026.ods").CanDownload);
        await service.ExecuteDownloadAsync(chosen, state, settings, new FakeDriveLookup(), log, () => { }, cancellationToken: token);

        var backups = Directory.GetFiles(Path.Combine(sklep, "Záloha")).Select(Path.GetFileName).ToList();
        Assert.Single(backups, name => name!.StartsWith("Měsíční přehled 2026-11 ", StringComparison.Ordinal));
        Assert.Single(backups, name => name!.StartsWith("Instrukce 2026 ", StringComparison.Ordinal) && name.EndsWith(" (2).ods", StringComparison.Ordinal));
        Assert.True(Directory.Exists(Path.Combine(sklep, "Archiv", lastYear, $"{lastYear}-10-15")));
        Assert.True(File.Exists(Path.Combine(sklep, "Archiv", lastYear, $"Seznam nářadí {lastYear}-12-15-10-20.ods")));

        var upload = await service.PrepareUploadAsync(items, state, cancellationToken: token);
        var uploading = upload.Items.Where(item => item.CanUpload).ToList();
        Assert.Equal(new[] { "Stav sklepu nářadí.ods", "Štítek románu.lbx", "Nářadí.ods" }, uploading.Select(item => item.Item.FileName));
        Assert.True(uploading.Single(item => item.Item.FileName == "Nářadí.ods").ServerBackupExists);
        Assert.False(upload.Items.Single(item => item.Item.FileName == "Revize 2026.ods").CanUpload);
        var summary = await service.ExecuteUploadAsync(uploading, upload.PreparedAtUtc, state, settings, new FakeDriveLookup(), log, () => { }, cancellationToken: token);

        Assert.Equal(3, summary.Done);
        Assert.Single(Directory.GetFiles(Path.Combine(Target, "server", "UKÁZKA 1", "Záloha")));
        Assert.True(File.Exists(Path.Combine(Target, "server", "UKÁZKA 1", "Štítek románu.lbx")));
        Assert.Single(Directory.GetFiles(Path.Combine(Target, "server", "Dílna", "Záloha")));
        Assert.False(Directory.Exists(Path.Combine(Target, "server", "Revize")));
    }

    /// <summary>The managed folders of M3b (docs/rozbor_m3b.md, 19.1): every status of a folder and of a file in a folder.</summary>
    [Fact]
    public async Task Script_GivesEveryStatusOfTheManagedFolders()
    {
        var (exitCode, output) = RunScript("-Slozka", Target);
        Assert.True(exitCode == 0, output);
        var (settings, state) = Load();
        var folders = FolderCheckItem.ManagedFolders(settings);
        var token = TestContext.Current.CancellationToken;

        var local = await WithoutNetwork().CheckLocalAsync([], folders, state, cancellationToken: token);

        Assert.Equal(
            new Dictionary<string, ManagedFolderState>
            {
                ["Labels"] = ManagedFolderState.NotChecked,
                ["Originals"] = ManagedFolderState.ModifiedNotChecked,
                ["Nabídky"] = ManagedFolderState.ModifiedNotChecked,
                ["Podklady"] = ManagedFolderState.NotChecked,
                ["Fotky"] = ManagedFolderState.ModifiedNotChecked,
            },
            local.Folders.ToDictionary(folder => folder.Folder.Name, folder => folder.State));

        var round = await WithoutNetwork().CheckAsync([], folders, state, cancellationToken: token);
        var results = round.Folders.ToDictionary(folder => folder.Folder.Name);

        Assert.Equal(ManagedFolderState.Unchanged, results["Labels"].State);
        Assert.Equal(3, results["Labels"].Files.Count);
        Assert.Equal(ManagedFolderState.ServerFolderMissing, results["Fotky"].State);
        Assert.False(results["Fotky"].MainFolderMissing);
        Assert.Equal(ManagedFolderState.ServerUnavailable, results["Podklady"].State);

        var pictures = results["Originals"];
        Assert.Equal(ManagedFolderState.Conflict, pictures.State);
        Assert.Equal(
            new Dictionary<string, FolderFileState>
            {
                ["Román A1.jpg"] = FolderFileState.Unchanged,
                ["Román A2.jpg"] = FolderFileState.ChangedOnServer,
                ["Román A3.jpg"] = FolderFileState.ChangedOnPc,
                ["Román A4.jpg"] = FolderFileState.Conflict,
                ["Román A5.jpg"] = FolderFileState.Unchanged,
                ["Román B1.jpg"] = FolderFileState.NewOnServer,
                [Join("Sklep 2027", "Román D1.jpg")] = FolderFileState.NewOnServer,
                ["Román B2.jpg"] = FolderFileState.NewOnPc,
                ["Román C1.jpg"] = FolderFileState.DeletedOnServer,
                ["Román C2.jpg"] = FolderFileState.DeletedOnPc,
                ["Román E1.jpg"] = FolderFileState.Unchanged,
                ["Román E2.jpg"] = FolderFileState.NotCompared,
                ["Román E3.jpg"] = FolderFileState.Conflict,
            },
            pictures.Files.ToDictionary(file => file.RelativePath, file => file.State));
        Assert.Equal(new[] { "Román A5.jpg", "Román E1.jpg" }, Paths(pictures.Files.Where(file => file.NeedsBaseline).Select(file => file.RelativePath)));
        Assert.Equal(3, pictures.Skipped);
        Assert.Equal(
            Details(
                TextFormat.Format(Strings.FolderDetails_Files, 13),
                TextFormat.Format(Strings.FolderDetails_FromServer, 4),
                TextFormat.Format(Strings.FolderDetails_FromPc, 2),
                TextFormat.Format(Strings.FolderDetails_Conflicts, 2),
                TextFormat.Format(Strings.FolderDetails_Deleted, 2)),
            ManagedFolderRowViewModel.DetailOf(pictures, workingFoldersOnNas: false));
        var leftover = Assert.Single(round.LeftoverTemps, folder => folder.Folder.EndsWith(Join("UKÁZKA 1", "Originals"), StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith(Join(Target, "prace"), leftover.Folder, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new[] { "Román A1.jpg.sf-0a1b2c3d.tmp" }, leftover.Files);

        var orders = results["Nabídky"];
        Assert.Equal(ManagedFolderState.DownloadAndUpload, orders.State);
        Assert.Equal(
            Details(
                TextFormat.Format(Strings.FolderDetails_Files, 6),
                TextFormat.Format(Strings.FolderDetails_FromServer, 1),
                TextFormat.Format(Strings.FolderDetails_FromPc, 2),
                TextFormat.Format(Strings.FolderDetails_InUse, 1)),
            ManagedFolderRowViewModel.DetailOf(orders, workingFoldersOnNas: false));
        var summary = Assert.Single(orders.Files, file => file.State == FolderFileState.Locked);
        Assert.Equal("Souhrn nabídek.ods", summary.RelativePath);
        Assert.Equal(FolderFileState.ChangedOnPc, summary.Comparison);
        Assert.Equal(("Jana Dvořáková", "PC-SKLEP"), (summary.ServerLock?.User, summary.ServerLock?.Host));
        Assert.Equal(FolderFileState.NewOnServer, orders.Files.Single(file => file.RelativePath == Join("SKLEP", "2027", "Nabídka 2027-001.pdf")).State);
        Assert.Equal(FolderFileState.NewOnPc, orders.Files.Single(file => file.RelativePath == Join("Rýmy", "Nová", "Nabídka R-12.pdf")).State);
        Assert.Contains("Rýmy", orders.ServerFolders);
        Assert.DoesNotContain(Join("Rýmy", "Nová"), orders.ServerFolders);
    }

    /// <summary>
    /// The managed folders of M3b with the default choice of the windows (docs/rozbor_m3b.md, 19.2, steps 5 and 7): the
    /// download writes only on the PC, the upload only the new and the changed files with the new subfolder, without any
    /// backup; the folders that are missing or do not answer are blocked and nothing is created for them.
    /// </summary>
    [Fact]
    public async Task Script_ManagedFolders_DownloadAndUpload_DoWhatTheScriptSays()
    {
        var (exitCode, output) = RunScript("-Slozka", Target);
        Assert.True(exitCode == 0, output);
        var (settings, state) = Load();
        var folders = FolderCheckItem.ManagedFolders(settings);
        var service = OperationService();
        var log = new AppLog(null);
        var token = TestContext.Current.CancellationToken;
        var server = Join(Target, "server");
        var serverPictures = Join(server, "UKÁZKA 1", "Originals");
        var serverOrders = Join(server, "UKÁZKA 1", "Nabídky");
        var pictures = Join(Target, "prace", "UKÁZKA 1", "Originals");
        var orders = Join(Target, "prace", "UKÁZKA 1", "Nabídky");
        var serverBefore = Ws.DetailedSnapshot(server);
        var conflictsBefore = Ws.DetailedSnapshot(pictures).Where(line => line.Contains("Román A4", StringComparison.Ordinal) || line.Contains("Román E3", StringComparison.Ordinal)).ToList();

        var download = await service.PlanDownloadAsync([], folders, state, cancellationToken: token);

        // The window of the download shows every folder; one with nothing to download is grey (6.1).
        var planned = download.Folders.ToDictionary(folder => folder.Item.Name);
        Assert.Empty(planned["Labels"].Files);
        Assert.False(planned["Fotky"].CanDownload);
        Assert.False(planned["Podklady"].CanDownload);
        var picturesPlan = planned["Originals"].Files;
        Assert.Equal(new[] { "Román A2.jpg", "Román B1.jpg", Join("Sklep 2027", "Román D1.jpg") }, Paths(picturesPlan.Where(file => file.SelectedByDefault).Select(file => file.RelativePath)));
        Assert.Equal(new[] { "Román A5.jpg", "Román E1.jpg", "Román E2.jpg" }, Paths(picturesPlan.Where(file => file.Action == FolderDownloadAction.Baseline).Select(file => file.RelativePath)));
        Assert.Equal(new[] { "Román A4.jpg", "Román E3.jpg" }, Paths(picturesPlan.Where(file => file.Action == FolderDownloadAction.Blocked).Select(file => file.RelativePath)));
        Assert.Equal(new[] { "Román C2.jpg" }, Paths(picturesPlan.Where(file => file.Action == FolderDownloadAction.Return).Select(file => file.RelativePath)));
        Assert.Equal(new[] { Join("SKLEP", "2027", "Nabídka 2027-001.pdf") }, Paths(planned["Nabídky"].Files.Where(file => file.SelectedByDefault).Select(file => file.RelativePath)));

        var downloadChoices = download.Folders
            .Where(folder => folder.CanDownload)
            .Select(folder => new FolderDownloadChoice(folder, folder.Files.Where(file => file.SelectedByDefault || file.Action == FolderDownloadAction.Baseline).ToList()))
            .ToList();
        var downloaded = await service.ExecuteDownloadAsync([], downloadChoices, state, settings, new FakeDriveLookup(), log, () => { }, cancellationToken: token);

        // Done: A2, B1, D1 and 2027-001; skipped: the conflicts A4 and E3 that could not be chosen.
        Assert.Equal((4, 2, 0), (downloaded.Done, downloaded.Skipped, downloaded.Failed));
        Assert.Equal(serverBefore, Ws.DetailedSnapshot(server));
        Assert.Equal(File.ReadAllBytes(Join(serverPictures, "Román A2.jpg")), File.ReadAllBytes(Join(pictures, "Román A2.jpg")));
        Assert.True(File.Exists(Join(pictures, "Román B1.jpg")));
        Assert.True(File.Exists(Join(pictures, "Sklep 2027", "Román D1.jpg")));
        Assert.True(File.Exists(Join(orders, "SKLEP", "2027", "Nabídka 2027-001.pdf")));
        Assert.False(File.Exists(Join(pictures, "Román C2.jpg")));
        Assert.Equal(conflictsBefore, Ws.DetailedSnapshot(pictures).Where(line => line.Contains("Román A4", StringComparison.Ordinal) || line.Contains("Román E3", StringComparison.Ordinal)).ToList());
        var picturesState = state.FindFolder(folders.Single(folder => folder.Name == "Originals").Folder.Id)!;
        Assert.NotNull(picturesState.Find("Román E2.jpg"));
        Assert.Null(picturesState.Find("Román E3.jpg"));

        var upload = await service.PrepareUploadAsync([], folders, state, cancellationToken: token);

        // The window of the upload shows only the folders with something to upload or that cannot be uploaded (7.1).
        var toUpload = upload.Folders.ToDictionary(folder => folder.Item.Name);
        Assert.DoesNotContain("Labels", toUpload.Keys);
        Assert.Equal(Strings.Upload_Folder_Missing, toUpload["Fotky"].Blocked);
        Assert.False(toUpload["Podklady"].CanUpload);
        var picturesUpload = toUpload["Originals"].Files;
        Assert.Equal(new[] { "Román A3.jpg", "Román B2.jpg" }, Paths(picturesUpload.Where(file => file.SelectedByDefault).Select(file => file.RelativePath)));
        Assert.Equal(new[] { "Román C1.jpg" }, Paths(picturesUpload.Where(file => file.Action == FolderUploadAction.Return).Select(file => file.RelativePath)));
        Assert.Equal(new[] { "Román A4.jpg", "Román E3.jpg" }, Paths(picturesUpload.Where(file => file.Action == FolderUploadAction.Blocked).Select(file => file.RelativePath)));
        var ordersUpload = toUpload["Nabídky"].Files;
        Assert.Equal(new[] { Join("Pohádky", "Nabídka 2026-033.pdf"), Join("Rýmy", "Nová", "Nabídka R-12.pdf") }, Paths(ordersUpload.Where(file => file.SelectedByDefault).Select(file => file.RelativePath)));
        Assert.Equal(new[] { Join("Rýmy", "Nová") }, ordersUpload.Single(file => file.Action == FolderUploadAction.New).NewFolders);
        var locked = Assert.Single(ordersUpload, file => file.Action == FolderUploadAction.Blocked);
        Assert.Equal("Souhrn nabídek.ods", locked.RelativePath);
        Assert.Contains("Jana Dvořáková", locked.Blocked, StringComparison.Ordinal);

        var summaryOnServer = File.ReadAllBytes(Join(serverOrders, "Souhrn nabídek.ods"));
        var uploadChoices = upload.Folders
            .Where(folder => folder.CanUpload && folder.Files.Any(file => file.SelectedByDefault))
            .Select(folder => new FolderUploadChoice(folder, folder.Files.Where(file => file.SelectedByDefault || file.Action == FolderUploadAction.Baseline).ToList()))
            .ToList();
        var uploaded = await service.ExecuteUploadAsync([], uploadChoices, upload.PreparedAtUtc, state, settings, new FakeDriveLookup(), log, () => { }, cancellationToken: token);

        // Done: B2, A3, R-12 and 2026-033; skipped: the conflicts A4 and E3 and Souhrn nabídek.ods open on the server.
        Assert.Equal((4, 3, 0), (uploaded.Done, uploaded.Skipped, uploaded.Failed));
        Assert.Equal(File.ReadAllBytes(Join(pictures, "Román B2.jpg")), File.ReadAllBytes(Join(serverPictures, "Román B2.jpg")));
        Assert.Equal(File.ReadAllBytes(Join(pictures, "Román A3.jpg")), File.ReadAllBytes(Join(serverPictures, "Román A3.jpg")));
        Assert.Equal(File.ReadAllBytes(Join(orders, "Pohádky", "Nabídka 2026-033.pdf")), File.ReadAllBytes(Join(serverOrders, "Pohádky", "Nabídka 2026-033.pdf")));
        Assert.True(File.Exists(Join(serverOrders, "Rýmy", "Nová", "Nabídka R-12.pdf")));
        Assert.False(File.Exists(Join(serverPictures, "Román C1.jpg")));
        Assert.Equal(summaryOnServer, File.ReadAllBytes(Join(serverOrders, "Souhrn nabídek.ods")));
        Assert.False(Directory.Exists(Join(server, "UKÁZKA 1", "Záloha")));
        Assert.False(Directory.Exists(Join(server, "Dílna", "Fotky")));
        Assert.Empty(Directory.GetFiles(server, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Script_TemporaryMode_HasANasThatDoesNotAnswer()
    {
        var (exitCode, output) = RunScript("-Slozka", Target, "-PrechodnyRezim");

        Assert.True(exitCode == 0, output);
        var store = new AppDataStore(Path.Combine(Target, "data"));
        Assert.True(store.LoadSettings(out _).WorkingFoldersOnNas);
        var states = await CheckAsync();
        Assert.Equal(FileState.WorkingFoldersUnavailable, states["Revize rozcestí.ods"]);
        Assert.Equal(14, states.Count);

        var (settings, state) = Load();
        var round = await WithoutNetwork().CheckAsync([], FolderCheckItem.ManagedFolders(settings), state, cancellationToken: TestContext.Current.CancellationToken);
        var folders = round.Folders.ToDictionary(folder => folder.Folder.Name);
        Assert.Equal(6, folders.Count);
        Assert.Equal(ManagedFolderState.WorkingFoldersUnavailable, folders["Výkresy"].State);
        Assert.Equal(ManagedFolderState.Conflict, folders["Originals"].State);
        Assert.Equal(
            Details(
                TextFormat.Format(Strings.FolderDetails_Files, 13),
                TextFormat.Format(Strings.FolderDetails_FromServer, 4),
                TextFormat.Format(Strings.FolderDetails_FromPc_OnNas, 2),
                TextFormat.Format(Strings.FolderDetails_Conflicts, 2),
                TextFormat.Format(Strings.FolderDetails_Deleted, 2)),
            ManagedFolderRowViewModel.DetailOf(folders["Originals"], workingFoldersOnNas: true));
    }

    [Fact]
    public void Script_RefusesAFolderThatIsNotEmpty()
    {
        TempWorkspace.WriteFile(Path.Combine(Target, "důležité.ods"), "nesmí zmizet");

        var (exitCode, _) = RunScript("-Slozka", Target);

        Assert.NotEqual(0, exitCode);
        Assert.Equal(["důležité.ods"], Directory.GetFileSystemEntries(Target).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("StorageFerry")]
    [InlineData(@"StorageFerry\zkouska")]
    [InlineData("")]
    public void Script_RefusesTheRealData(string inAppData)
    {
        var (exitCode, _) = RunScript("-Slozka", Path.Combine(AppData, inAppData));

        Assert.NotEqual(0, exitCode);
        Assert.False(Directory.Exists(AppData));
    }

    [Fact]
    public void Script_RefusesANetworkPath()
    {
        var (exitCode, _) = RunScript("-Slozka", @"\\192.0.2.1\firma\zkouska");

        Assert.NotEqual(0, exitCode);
    }
}
