// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// Links in the main window (docs/rozbor_m4b.md, 3.2 and 3.3): the log warns about each link that prevents a write once per
/// run and not about each file, the rows name the link in the details, and the windows do not let choose what would be
/// written through it. The links are real junctions, everything lies in the workspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class MainViewModelLinkTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly List<MainViewModel> _created = [];
    private readonly FolderGroup _group;
    private readonly ManagedFolder _folder = new() { Name = "Výkresy" };
    private readonly SyncStateData _state = new();

    public MainViewModelLinkTests()
    {
        _group = _ws.CreateGroup("UKÁZKA 1", false, "Ceník.ods", "Stav sklepu.ods");
        foreach (var file in _group.Files)
            Baselines.Download(_group, file, _state);
        _group.ManagedFolders.Add(_folder);
        TempWorkspace.WriteFile(OnServer("Hala.pdf"), "hala", FolderFixture.Earlier);
        Baselines.DownloadFolderFile(_group, _folder, "Hala.pdf", _state);
    }

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        _ws.Dispose();
    }

    private string OnServer(string path) => Path.Combine(_group.ServerRoot, "Výkresy", path);

    private string OnPc(string path) => Path.Combine(_group.PcRoot, "Výkresy", path);

    private string Working(string name) => Path.Combine(_group.PcRoot, "Working", name);

    private static string FolderIsLink(string name, string folder) => "Warning: " + TextFormat.Format(Strings.Log_FolderIsLink, name, folder);

    private async Task<MainViewModel> StartAsync(ICheckReader? reader = null)
    {
        var store = new AppDataStore(_ws.AppData);
        store.SaveSettings(TempWorkspace.CreateSettings(_group));
        store.SaveState(_state);
        var service = new ServerSyncService
        {
            Reader = reader ?? new FileSystemCheckReader(),
            Processes = new FakeProcessList(),
            FinalCheckGap = TimeSpan.Zero,
            LocalTempFolder = Path.Combine(_ws.Root, "localtemp"),
        };
        var vm = new MainViewModel(new AppVersion("0.4.1", "1a2b3c4"), AppLanguage.English, store, new AppLog(null), _dialogs, new FakeShell(), new ImmediateDispatcher(), new FakeDriveLookup(), service);
        _created.Add(vm);
        await vm.InitializeAsync();
        return vm;
    }

    /// <summary>The lines about links and errors in the order they came; the window shows the newest first.</summary>
    private static List<string> Problems(MainViewModel vm)
    {
        // The text follows the language of Windows, so the information about a skipped link is found by its key.
        var linkSkipped = Strings.Log_FolderLinkSkipped.Split("{1}")[1];
        return vm.LogEntries.Reverse()
            .Where(entry => entry.Level is LogLevel.Warning or LogLevel.Error || entry.Message.EndsWith(linkSkipped, StringComparison.Ordinal))
            .Select(entry => $"{entry.Level}: {entry.Message}")
            .ToList();
    }

    // ------------------------------------------------------------------ The log (3.3)

    [Fact]
    public async Task ALinkInPlaceOfAFolder_IsLoggedOncePerRunAndNotForEachFile()
    {
        var serverBackup = Path.Combine(_group.ServerRoot, "Backup");
        var pcBackup = Path.Combine(_group.PcRoot, "Backup");
        _ws.MoveElsewhereAndLink(serverBackup);
        _ws.MoveElsewhereAndLink(pcBackup);
        _ws.MoveElsewhereAndLink(OnServer(string.Empty).TrimEnd('\\'));

        var vm = await StartAsync();
        Assert.Equal([FolderIsLink("UKÁZKA 1", pcBackup)], Problems(vm));

        await vm.CheckServerCommand.ExecuteAsync();
        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal(
            new[] { FolderIsLink("UKÁZKA 1", pcBackup), FolderIsLink("UKÁZKA 1", serverBackup), FolderIsLink("Výkresy", OnServer(string.Empty).TrimEnd('\\')) }.Order(StringComparer.Ordinal),
            Problems(vm).Order(StringComparer.Ordinal));
        var links = TextFormat.Format(Strings.Check_FolderIsLink, serverBackup) + " " + TextFormat.Format(Strings.Check_FolderIsLink, pcBackup);
        Assert.All(vm.Files, row => Assert.Equal((Strings.Check_Ok + " " + links, Strings.Check_Ok + " " + links), (row.Detail, row.DetailToolTip)));
    }

    [Fact]
    public async Task ALinkInTheWayOfFiles_IsOneWarningAndNotALineForEachFile()
    {
        var link = OnServer("Sklep");
        TempWorkspace.CreateJunction(link, Path.Combine(_ws.Elsewhere, "Sklep"));
        TempWorkspace.WriteFile(OnPc(@"Sklep\Román.pdf"), "román");
        TempWorkspace.WriteFile(OnPc(@"Sklep\Poezie.pdf"), "poezie");
        var vm = await StartAsync();

        await vm.CheckServerCommand.ExecuteAsync();
        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal(["Warning: " + TextFormat.Format(Strings.Log_FolderLinkSkipped, "Výkresy", link)], Problems(vm));
        Assert.Equal(2, vm.ManagedFolders[0].Result!.Count(FolderFileState.Error));
    }

    /// <summary>Known since the first check as an information; the warning comes when it prevents something.</summary>
    [Fact]
    public async Task ALinkThatPreventsNothing_IsAnInformationUntilAFileNeedsIt()
    {
        var link = OnServer("Sklep");
        TempWorkspace.CreateJunction(link, Path.Combine(_ws.Elsewhere, "Sklep"));
        var line = TextFormat.Format(Strings.Log_FolderLinkSkipped, "Výkresy", link);
        var vm = await StartAsync();

        await vm.CheckServerCommand.ExecuteAsync();
        await vm.CheckServerCommand.ExecuteAsync();
        Assert.Equal(["Info: " + line], Problems(vm));

        TempWorkspace.WriteFile(OnPc(@"Sklep\Román.pdf"), "román");
        await vm.CheckServerCommand.ExecuteAsync();
        await vm.CheckServerCommand.ExecuteAsync();
        Assert.Equal(["Info: " + line, "Warning: " + line], Problems(vm));
    }

    [Fact]
    public async Task AHiddenItemInTheWayOfFiles_IsOneWarningWithItsReason()
    {
        var hidden = Directory.CreateDirectory(OnServer("Sklep"));
        hidden.Attributes |= FileAttributes.Hidden;
        TempWorkspace.WriteFile(OnPc(@"Sklep\Román.pdf"), "román");
        TempWorkspace.WriteFile(OnPc(@"Sklep\Poezie.pdf"), "poezie");
        var vm = await StartAsync();

        await vm.CheckServerCommand.ExecuteAsync();
        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal([$"Warning: Výkresy: {TextFormat.Format(Strings.FolderFile_SkippedOnServer, hidden.FullName)}"], Problems(vm));
    }

    /// <summary>An item whose name is no valid name (docs/bezpecnost.md, finding 6): one warning per run, again when others appear.</summary>
    [Fact]
    public async Task ItemsWithAnInvalidName_AreOneWarning()
    {
        FolderEntry Forged(string name) => new(name, 1, DateTime.UtcNow, FileAttributes.Archive);
        var folder = OnServer(string.Empty).TrimEnd('\\');
        var entries = new[] { Forged(@"..\Working\Ceník.ods"), Forged("..") };
        var vm = await StartAsync(new ForgedCheckReader(folder, entries));

        await vm.CheckServerCommand.ExecuteAsync();
        await vm.CheckServerCommand.ExecuteAsync();
        entries[1] = Forged("x:y");
        await vm.CheckServerCommand.ExecuteAsync();

        string Line(params string[] names) => "Warning: " + TextFormat.Format(Strings.Log_FolderInvalidNames, "Výkresy", names.Length, string.Join(", ", names.Select(name => Path.Join(folder, name))));
        Assert.Equal([Line(@"..\Working\Ceník.ods", ".."), Line(@"..\Working\Ceník.ods", "x:y")], Problems(vm));
    }

    /// <summary>The files have the status Error, but the reason is one: the link.</summary>
    [Fact]
    public async Task ALinkThatLeadsNowhere_IsOneWarningAndNotAnErrorOfEachFile()
    {
        var working = Path.GetDirectoryName(Working("Ceník.ods"))!;
        _ws.LinkToNowhere(working);
        _ws.LinkToNowhere(Path.GetDirectoryName(OnPc("Hala.pdf"))!);

        var vm = await StartAsync();

        Assert.Equal([FolderIsLink("UKÁZKA 1", working), FolderIsLink("Výkresy", Path.GetDirectoryName(OnPc("Hala.pdf"))!)], Problems(vm));
        Assert.All(vm.Files, row => Assert.Equal((Strings.Status_Error, TextFormat.Format(Strings.Check_FolderIsLink, working)), (row.StatusText, row.Detail)));
    }

    // ------------------------------------------------------------------ The windows (3.2)

    [Fact]
    public async Task TheUpload_DoesNotLetChooseWhatALinkPrevents()
    {
        var serverBackup = Path.Combine(_group.ServerRoot, "Backup");
        _ws.MoveElsewhereAndLink(serverBackup);
        TempWorkspace.CreateJunction(OnServer("Sklep"), Path.Combine(_ws.Elsewhere, "Sklep"));
        TempWorkspace.WriteFile(Working("Ceník.ods"), "moje úprava");
        TempWorkspace.WriteFile(OnPc(@"Sklep\Román.pdf"), "román");
        TempWorkspace.WriteFile(OnPc(@"Nové\Schéma.pdf"), "schéma");
        var elsewhere = _ws.DetailedSnapshot(_ws.Elsewhere);
        var vm = await StartAsync();

        await vm.UploadCommand.ExecuteAsync();

        var window = Assert.Single(_dialogs.UploadWindows);
        var file = Assert.Single(window.Items);
        file.IsSelected = true;
        Assert.Equal((false, TextFormat.Format(Strings.Check_FolderIsLink, serverBackup)), (file.IsSelected, file.Reason));
        var folder = Assert.Single(window.Folders);
        Assert.Equal((1, 1), (folder.SelectedCount, folder.BlockedCount));
        Assert.Equal([OnServer("Nové")], folder.NewSubfolders);
        Assert.True(File.Exists(OnServer(@"Nové\Schéma.pdf")));
        Assert.NotEqual("moje úprava", File.ReadAllText(Path.Combine(_group.ServerRoot, "Ceník.ods")));
        Assert.Equal(elsewhere, _ws.DetailedSnapshot(_ws.Elsewhere));
    }

    [Fact]
    public async Task TheDownload_DoesNotLetChooseWhatALinkPrevents()
    {
        var pcBackup = Path.Combine(_group.PcRoot, "Backup");
        _ws.MoveElsewhereAndLink(pcBackup);
        TempWorkspace.CreateJunction(OnPc("Stavba"), Path.Combine(_ws.Elsewhere, "Stavba"));
        TempWorkspace.WriteFile(Path.Combine(_group.ServerRoot, "Ceník.ods"), "kolega doplnil");
        TempWorkspace.WriteFile(OnServer(@"Stavba\Hala.jpg"), "hala");
        TempWorkspace.WriteFile(OnServer("Dvůr.jpg"), "dvůr");
        var elsewhere = _ws.DetailedSnapshot(_ws.Elsewhere);
        var vm = await StartAsync();

        await vm.DownloadCommand.ExecuteAsync();

        var window = Assert.Single(_dialogs.DownloadWindows);
        foreach (var file in window.Items)
        {
            file.IsSelected = true;
            Assert.Equal((false, TextFormat.Format(Strings.Check_FolderIsLink, pcBackup)), (file.IsSelected, file.Reason));
        }
        var folder = Assert.Single(window.Folders);
        Assert.Equal((1, 1), (folder.SelectedCount, folder.BlockedCount));
        Assert.True(File.Exists(OnPc("Dvůr.jpg")));
        Assert.NotEqual("kolega doplnil", File.ReadAllText(Working("Ceník.ods")));
        Assert.Equal(elsewhere, _ws.DetailedSnapshot(_ws.Elsewhere));
    }
}
