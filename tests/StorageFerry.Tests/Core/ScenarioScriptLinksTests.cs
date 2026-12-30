// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The test states with links (tools/zkusebni_stavy.ps1 -Odkazy, docs/rozbor_m4b.md, 8): the classes of the application go
/// through the procedure of 8.2 with them, and the script then finds the folder where all links lead without a change.
/// </summary>
public sealed class ScenarioScriptLinksTests : ScenarioScript
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Elsewhere => Path.Combine(Target, "jinam");

    private string OnServer(string path) => Path.Combine(Target, "server", path);

    private string InWork(string path) => Path.Combine(Target, "prace", path);

    private static string IsLink(string folder) => TextFormat.Format(Strings.Check_FolderIsLink, folder);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Script_TheProcedureWithLinks_WritesNothingThroughThem(bool temporaryMode)
    {
        var (exitCode, output) = RunScript(temporaryMode ? ["-Slozka", Target, "-Odkazy", "-PrechodnyRezim"] : ["-Slozka", Target, "-Odkazy"]);
        Assert.True(exitCode == 0, output);
        var (settings, state) = Load();
        Assert.Equal(temporaryMode, settings.WorkingFoldersOnNas);
        var items = CheckItem.ActiveFiles(settings);
        var folders = FolderCheckItem.ManagedFolders(settings);
        var service = OperationService();
        var log = new AppLog(null);
        var lines = new List<string>();
        log.EntryAdded += (_, entry) => lines.Add($"{entry.Level}: {entry.Message}");
        var elsewhere = Ws.DetailedSnapshot(Elsewhere);
        string serverBackup = OnServer(@"Odkazy server\Záloha"), pictures = OnServer(@"Odkazy server\Obrázky"), pcBackup = InWork(@"Odkazy PC\Záloha"), working = InWork(@"Odkazy pracovní\Pracovní");

        // Step 1: Check server.
        var round = await service.CheckAsync(items, folders, state, cancellationToken: Token);

        Assert.Equal(
            [
                ("Seznam materiálu.ods", FileState.ModifiedOnPc), ("Nový soupis.ods", FileState.NewOnPc), ("Přehled materiálu.ods", FileState.ChangedOnServer),
                ("Ceník.ods", FileState.Conflict), ("Instrukce.ods", FileState.ChangedOnServer), ("Stav sklepu.ods", FileState.ModifiedOnPc),
            ],
            round.Results.Select(result => (result.File.FileName, result.State)));
        Assert.Equal(
            [("Obrázky", ManagedFolderState.DownloadAndUpload, 0), ("Výkresy", ManagedFolderState.ToUpload, 2), ("Fotky", ManagedFolderState.ToDownload, 1)],
            round.Folders.Select(folder => (folder.Folder.Name, folder.State, folder.Count(FolderFileState.Error))));
        Assert.Equal([serverBackup, pcBackup, working, pictures], round.FolderLinks.Select(link => link.Path));
        Assert.Equal(
            new[] { OnServer(@"Odkazy server\Výkresy\Sklep"), OnServer(@"Odkazy server\Výkresy\Sklep"), InWork(@"Odkazy PC\Fotky\Stavba") },
            round.Folders.SelectMany(folder => folder.Files).Select(file => file.InTheWay?.Path).OfType<string>());

        // Step 2: Upload to company, all but Nové\Schéma.pdf.
        var upload = await service.PrepareUploadAsync(items, folders, state, cancellationToken: Token);

        Assert.Equal(
            [("Seznam materiálu.ods", IsLink(serverBackup)), ("Nový soupis.ods", null), ("Ceník.ods", IsLink(pcBackup)), ("Stav sklepu.ods", null)],
            upload.Items.Select(item => (item.Item.FileName, item.Blocked)));
        Assert.Equal([("Obrázky", IsLink(pictures)), ("Výkresy", null)], upload.Folders.Select(folder => (folder.Item.Name, folder.Blocked)));
        var drawings = upload.Folders[1];
        Assert.Equal(
            [("Hala.pdf", FolderUploadAction.New), (@"Nové\Schéma.pdf", FolderUploadAction.New), (@"Sklep\Poezie.pdf", FolderUploadAction.Blocked), (@"Sklep\Román.pdf", FolderUploadAction.Blocked)],
            drawings.Files.Select(file => (file.RelativePath, file.Action)));
        Assert.Equal(["Nové"], drawings.Files.SelectMany(file => file.NewFolders));

        var summary = await service.ExecuteUploadAsync(
            upload.Items.Where(item => item.CanUpload).ToList(), [new FolderUploadChoice(drawings, drawings.Files.Where(file => file.RelativePath == "Hala.pdf").ToList())],
            upload.PreparedAtUtc, state, settings, new FakeDriveLookup(), log, () => { }, cancellationToken: Token);

        Assert.Equal((3, 2, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.True(File.Exists(OnServer(@"Odkazy server\Nový soupis.ods")));
        Assert.True(File.Exists(OnServer(@"Odkazy server\Výkresy\Hala.pdf")));
        Assert.Single(Directory.GetFiles(OnServer(@"Odkazy pracovní\Záloha")));
        var lastYear = (DateTime.Now.Year - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var stays = InWork($@"Odkazy pracovní\Záloha\Stav sklepu {lastYear}-12-15-10-20.ods");
        Assert.True(File.Exists(stays));
        Assert.Contains(lines, line => line.StartsWith("Warning: ", StringComparison.Ordinal) && line.Contains(InWork($@"Odkazy pracovní\Archiv\{lastYear}"), StringComparison.Ordinal));

        // Step 3: Download from company with the default choice.
        var download = await service.PlanDownloadAsync(items, folders, state, cancellationToken: Token);

        Assert.Equal(
            [
                ("Seznam materiálu.ods", null), ("Nový soupis.ods", null), ("Přehled materiálu.ods", null),
                ("Ceník.ods", IsLink(pcBackup)), ("Instrukce.ods", IsLink(pcBackup)), ("Stav sklepu.ods", IsLink(working)),
            ],
            download.Items.Select(item => (item.Item.FileName, item.Blocked)));
        var chosen = download.Items.Where(item => item.SelectedByDefault).ToList();
        Assert.Equal(["Přehled materiálu.ods"], chosen.Select(item => item.Item.FileName));
        Assert.All(download.Folders, folder => Assert.True(folder.CanDownload));
        Assert.Equal([@"Stavba\Hala.jpg"], download.Folders.SelectMany(folder => folder.Files).Where(file => file.Action == FolderDownloadAction.Blocked).Select(file => file.RelativePath));

        summary = await service.ExecuteDownloadAsync(
            chosen, download.Folders.Select(folder => new FolderDownloadChoice(folder, folder.Files.Where(file => file.SelectedByDefault).ToList())).ToList(),
            state, settings, new FakeDriveLookup(), log, () => { }, cancellationToken: Token);

        Assert.Equal((3, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.True(File.Exists(InWork(@"Odkazy PC\Fotky\Dvůr.jpg")));
        Assert.True(File.Exists(InWork(@"Odkazy server\Obrázky\Rozcestí.jpg")));

        // Step 4: a link in place of the new subfolder after the window opened.
        upload = await service.PrepareUploadAsync(items, folders, state, cancellationToken: Token);
        drawings = upload.Folders.Single(folder => folder.Item.Name == "Výkresy");
        var added = OnServer(@"Odkazy server\Výkresy\Nové");
        TempWorkspace.CreateJunction(added, Elsewhere);
        lines.Clear();

        summary = await service.ExecuteUploadAsync(
            [], [new FolderUploadChoice(drawings, drawings.Files.Where(file => file.RelativePath == @"Nové\Schéma.pdf").ToList())],
            upload.PreparedAtUtc, state, settings, new FakeDriveLookup(), log, () => { }, cancellationToken: Token);

        // Skipped are the two files behind the link Sklep, as in step 2, and this one.
        Assert.Equal((0, 3, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Contains(lines, line => line.Contains(@"Nové\Schéma.pdf", StringComparison.Ordinal) && line.Contains(TextFormat.Format(Strings.Reason_FolderIsLink, added), StringComparison.Ordinal));

        // Step 5: the script compares the folder where the links lead.
        Assert.Equal(elsewhere, Ws.DetailedSnapshot(Elsewhere));
        (exitCode, output) = RunScript("-Slozka", Target, "-OveritJinam");
        Assert.True(exitCode == 0, output);
        Assert.Contains("je beze zm", output, StringComparison.Ordinal);
    }

    /// <summary>The comparison finds a new, a missing and a changed file and an empty folder, and it writes nothing.</summary>
    [Fact]
    public void Script_FindsWhatWasWrittenThroughALink()
    {
        var (exitCode, output) = RunScript("-Slozka", Target, "-Odkazy");
        Assert.True(exitCode == 0, output);
        File.WriteAllText(Path.Combine(Elsewhere, "Sklep", "Novy.pdf"), "nový");
        Directory.CreateDirectory(Path.Combine(Elsewhere, "Stavba", "Prazdna"));
        File.AppendAllText(Path.Combine(Elsewhere, "Sklep", "Poezie.pdf"), "přepsaný");
        File.Delete(Directory.GetFiles(Path.Combine(Elsewhere, "Stavba"))[0]);
        var before = Ws.DetailedSnapshot(Target);

        (exitCode, output) = RunScript("-Slozka", Target, "-OveritJinam");

        Assert.Equal(1, exitCode);
        var found = output.Split(["\r\n", "\n"], StringSplitOptions.None).Where(line => line.StartsWith("  - ", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, found.Count);
        Assert.EndsWith(@"bylo: Sklep\Novy.pdf", found[0], StringComparison.Ordinal);
        Assert.EndsWith(@"bylo: Stavba\Prazdna\", found[1], StringComparison.Ordinal);
        Assert.Contains(@": Stavba\", found[2], StringComparison.Ordinal);
        Assert.EndsWith(@"nilo se: Sklep\Poezie.pdf", found[3], StringComparison.Ordinal);
        Assert.Equal(before, Ws.DetailedSnapshot(Target));
    }

    /// <summary>Refused before anything is written; the reason is a part of the message without accents.</summary>
    [Theory]
    [InlineData("s -Odkazy pou", "-Odkazy", "-SlozkaNas")]
    [InlineData("se seznamem", "-OveritJinam", null)]
    public void Script_RefusesWhatMakesNoSenseWithLinks(string reason, string parameter, string? withNas)
    {
        var nas = Path.Combine(Ws.Nas, "M4b-zkouska");
        Directory.CreateDirectory(Target);
        var before = Ws.Snapshot();

        var (exitCode, output) = RunScript(withNas is null ? ["-Slozka", Target, parameter] : ["-Slozka", Target, parameter, withNas, nas]);

        Assert.True(exitCode != 0, output);
        Assert.Contains(reason, output.ReplaceLineEndings(string.Empty), StringComparison.Ordinal);
        Assert.Equal(before, Ws.Snapshot());
    }
}
