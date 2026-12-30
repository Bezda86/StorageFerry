// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Security.Cryptography;
using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The test states of the security (tools/zkusebni_stavy.ps1 -Zabezpeceni, docs/rozbor_m4c.md, 8.1): the main window and
/// its windows go through the procedure of 8.2 with them, and everything comes out as the script and the procedure say.
/// </summary>
public sealed class ScenarioScriptSecurityTests : ScenarioScript
{
    private const string Group = "Zabezpečení";
    private const string Programs = "Programy";
    private const string Photos = "Fotky";
    private const string Drawings = "Výkresy";
    private const string Labels = "Ikony";
    private const string PriceList = "Ceník.xlsx";

    /// <summary>A date copied from the window Properties of Windows: U+200E hides nothing, so the photo is transferred.</summary>
    private const string Dated = "Hala \u200E12. \u200Eříjna \u200E2026.jpg";

    private const string Hidden = "Výkres\u202Efdp.txt";
    private const string HiddenShown = "Výkres[U+202E]fdp.txt";

    private readonly FakeDialogs _dialogs = new();

    private string OnServer(string path) => Path.Combine(Target, "server", Group, path);

    private string InWork(string path) => Path.Combine(Target, "prace", Group, path);

    private string OnNas(string path) => Path.Combine(Target, "nas", Group, path);

    private static string MassChange(string folder, string place, int changed) => TextFormat.Format(Strings.Log_FolderMassChange, folder, place, changed, 30);

    private static string Question(string folder, int files, int known, string target) => TextFormat.Format(Strings.MassChange_Question, folder, files, known, target);

    /// <summary>The names of the files in the folder with the SHA-256 of their contents.</summary>
    private static SortedDictionary<string, string> Contents(string folder) =>
        new(Directory.GetFiles(folder).ToDictionary(path => Path.GetFileName(path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))), StringComparer.Ordinal);

    private static List<string> Warnings(MainViewModel vm) =>
        vm.LogEntries.Reverse().Where(entry => entry.Level is LogLevel.Warning or LogLevel.Error).Select(entry => entry.Message).ToList();

    /// <summary>The group Changed (30) of the folder in the window of the download.</summary>
    private static FolderFileGroupViewModel Changed(DownloadViewModel window, string folder) =>
        window.Folders.Single(item => item.Name == folder).Groups.Single(group => group.Header == TextFormat.Format(Strings.Download_Folder_GroupChanged, 30));

    private async Task<MainViewModel> StartAsync()
    {
        var vm = new MainViewModel(new AppVersion("0.4.1", null), AppLanguage.Czech, new AppDataStore(Path.Combine(Target, "data")), new AppLog(null), _dialogs, new FakeShell(), new ImmediateDispatcher(), new FakeDriveLookup(), OperationService());
        await vm.InitializeAsync();
        return vm;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Script_TheProcedureOfTheSecurity_ComesOutAsItSays(bool temporaryMode)
    {
        var (exitCode, output) = RunScript(temporaryMode ? ["-Slozka", Target, "-Zabezpeceni", "-PrechodnyRezim"] : ["-Slozka", Target, "-Zabezpeceni"]);
        Assert.True(exitCode == 0, output);
        Assert.Equal(temporaryMode, Load().Settings.WorkingFoldersOnNas);
        Assert.Equal(!temporaryMode, Directory.Exists(Path.Combine(Target, "nas")));
        var place = temporaryMode ? Strings.Folder_Place_Nas : Strings.Folder_Place_Pc;
        var server = Ws.DetailedSnapshot(Path.Combine(Target, "server"));
        var photos = Contents(InWork(Photos));
        var (drawings, oldDrawings) = (Contents(InWork(Drawings)), Contents(OnServer(Drawings)));
        Assert.Equal((30, 30, 25), (photos.Count, drawings.Count, drawings.Count(file => oldDrawings[file.Key] != file.Value)));

        // Step 1: Check server. The change on the PC is known right after the start.
        using var vm = await StartAsync();
        Assert.Equal([MassChange(Drawings, place, 25)], Warnings(vm));
        await vm.CheckServerCommand.ExecuteAsync();

        Assert.Equal(
            [
                MassChange(Drawings, place, 25),
                TextFormat.Format(Strings.Log_FolderNotTransferred, Programs, 6, $"nastroj.exe, skript.vbs, spustit.cmd, {HiddenShown}, Web.url, Zástupce.lnk"),
                MassChange(Photos, Strings.Folder_Place_Server, 30),
            ],
            Warnings(vm));
        Assert.Equal(Strings.Status_ChangedOnServer, Assert.Single(vm.Files).StatusText);
        Assert.Equal(
            [(Programs, Strings.FolderStatus_ToDownload), (Photos, Strings.FolderStatus_ToDownload), (Drawings, Strings.FolderStatus_ToUpload), (Labels, Strings.FolderStatus_ToDownload)],
            vm.ManagedFolders.Select(row => (row.Name, row.StatusText)));
        Assert.Contains(TextFormat.Format(Strings.FolderDetails_NotTransferred, 6), vm.ManagedFolders[0].Detail, StringComparison.Ordinal);
        Assert.Contains(TextFormat.Format(Strings.FolderDetails_MassChange, Strings.Folder_Place_Server), vm.ManagedFolders[1].Detail, StringComparison.Ordinal);
        Assert.Contains(TextFormat.Format(Strings.FolderDetails_MassChange, place), vm.ManagedFolders[2].Detail, StringComparison.Ordinal);
        Assert.Equal(TextFormat.Format(Strings.FolderDetails_Files, 30) + " · " + TextFormat.Format(Strings.FolderDetails_FromServer, 4), vm.ManagedFolders[3].Detail);

        // Step 2: the window Folder files with the six files and their reasons.
        using (var window = new ManagedFolderViewModel(vm.ManagedFolders[0]))
        {
            var blocked = window.Files.Where(file => file.StatusText == Strings.FolderFileStatus_NotTransferred).ToList();
            Assert.Equal(["nastroj.exe", "skript.vbs", "spustit.cmd", HiddenShown, "Web.url", "Zástupce.lnk"], blocked.Select(file => file.RelativePath));
            Assert.All(blocked, file => Assert.NotEmpty(file.Detail));
            Assert.Equal(8, window.AllFilesCount);
        }

        // Step 3: the download with the default choice, and the synchronization after it.
        await vm.DownloadCommand.ExecuteAsync();

        Assert.Empty(_dialogs.Confirmations);
        Assert.Equal(["Dvůr.jpg", Dated, "spustit.cmd"], Contents(InWork(Programs)).Keys);
        Assert.Equal(["Stavba 31.jpg", "Stavba 32.jpg"], Contents(InWork(Photos)).Keys.Except(photos.Keys));
        Assert.Equal(photos, Contents(InWork(Photos)).Where(file => photos.ContainsKey(file.Key)));
        Assert.Equal(Contents(OnServer(Labels)), Contents(InWork(Labels)));
        Assert.Equal(File.ReadAllBytes(OnServer(PriceList)), File.ReadAllBytes(InWork(Path.Combine("Pracovní", PriceList))));
        Assert.Equal(!temporaryMode, vm.NasNeedsAttention);
        if (!temporaryMode)
        {
            Assert.Equal(["Dvůr.jpg", Dated], Contents(OnNas(Programs)).Keys);
            Assert.Equal(oldDrawings, Contents(OnNas(Drawings)));
            Assert.Equal(Contents(InWork(Photos)), Contents(OnNas(Photos)));
            Assert.Contains(TextFormat.Format(Strings.Log_NasMassChange, Drawings, 25, 30), Warnings(vm));
        }

        // Step 4: the thirty changed photos are checked by the user; No, and then Yes. With the two new ones the folder has 32.
        _dialogs.OnChooseDownload = window =>
        {
            Assert.False(Changed(window, Photos).IsSelected);
            Changed(window, Photos).IsSelected = true;
            window.ConfirmCommand.Execute(null);
            return true;
        };
        _dialogs.OnConfirm = (_, _) => false;
        await vm.DownloadCommand.ExecuteAsync();
        Assert.Equal([Question(Photos, 30, 32, InWork(Photos))], _dialogs.Confirmations);
        Assert.Equal(photos, Contents(InWork(Photos)).Where(file => photos.ContainsKey(file.Key)));

        _dialogs.OnConfirm = (_, _) => true;
        await vm.DownloadCommand.ExecuteAsync();
        Assert.Equal(2, _dialogs.Confirmations.Count);
        Assert.Equal(Contents(OnServer(Photos)), Contents(InWork(Photos)));
        if (!temporaryMode)
            Assert.Equal(Contents(OnServer(Photos)), Contents(OnNas(Photos)));

        // Step 5: the window of the upload, closed with Cancel.
        _dialogs.OnConfirmUpload = _ => false;
        await vm.UploadCommand.ExecuteAsync();
        var upload = Assert.Single(_dialogs.UploadWindows);
        Assert.Empty(upload.Items);
        Assert.Equal([Programs, Drawings], upload.Folders.Select(folder => folder.Name));
        Assert.Equal(["spustit.cmd"], upload.Folders[0].LaterGroups.Single(group => group.IsBlocked).Files.Select(file => file.RelativePath));
        Assert.Equal((0, TextFormat.Format(Strings.Folder_MassChange, 25, 30)), (upload.Folders[1].SelectedCount, upload.Folders[1].MassChangeText));
        Assert.Equal(server, Ws.DetailedSnapshot(Path.Combine(Target, "server")));

        // Step 6: Sync now asks about the drawings; No, and then Yes.
        if (!temporaryMode)
        {
            _dialogs.Confirmations.Clear();
            _dialogs.OnConfirm = (_, _) => false;
            await vm.SyncNasCommand.ExecuteAsync();
            Assert.Equal(oldDrawings, Contents(OnNas(Drawings)));
            Assert.True(vm.NasNeedsAttention);

            _dialogs.OnConfirm = (_, _) => true;
            await vm.SyncNasCommand.ExecuteAsync();
            Assert.Equal([Question(Drawings, 25, 30, OnNas(Drawings)), Question(Drawings, 25, 30, OnNas(Drawings))], _dialogs.Confirmations);
            Assert.Equal(drawings, Contents(OnNas(Drawings)));
            Assert.False(vm.NasNeedsAttention);
        }

        // Step 7: every copy of the price list has the mark, without the address that is on the server.
        Assert.Contains("HostUrl=", TempWorkspace.MarkOf(OnServer(PriceList)), StringComparison.Ordinal);
        var copies = Directory.GetFiles(Target, "Ceník*.xlsx", SearchOption.AllDirectories).Where(path => !path.StartsWith(OnServer(""), StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(temporaryMode ? 3 : 6, copies.Count);
        Assert.All(copies, path => Assert.Equal("[ZoneTransfer]\r\nZoneId=3\r\n", TempWorkspace.MarkOf(path)));
    }

    /// <summary>With a folder on the real NAS the copies are only there (docs/rozbor_m4c.md, 8.2, step 8).</summary>
    [Fact]
    public void Script_WithAFolderOnNas_WritesTheCopiesOnlyThere()
    {
        Directory.CreateDirectory(Ws.Nas);
        var folder = Path.Combine(Ws.Nas, "M4c-zkouska");

        var (exitCode, output) = RunScript("-Slozka", Target, "-Zabezpeceni", "-SlozkaNas", folder);

        Assert.True(exitCode == 0, output);
        var (settings, state) = Load();
        Assert.Equal(Path.Combine(folder, Group), Assert.Single(settings.Groups).NasRoot);
        Assert.Equal(
            [Path.Combine(folder, Group, Photos), Path.Combine(folder, Group, Labels), Path.Combine(folder, Group, Drawings)],
            state.Nas.Folders.Values.Select(copies => copies.Path).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(Target, "nas")));
        Assert.Equal(30, Directory.GetFiles(Path.Combine(folder, Group, Drawings)).Length);
    }

    [Fact]
    public void Script_RefusesTheSecurityTogetherWithLinks()
    {
        var before = Ws.Snapshot();

        var (exitCode, output) = RunScript("-Slozka", Target, "-Zabezpeceni", "-Odkazy");

        Assert.True(exitCode != 0, output);
        Assert.Contains("-Odkazy s -Zabezpeceni pou", output.ReplaceLineEndings(string.Empty), StringComparison.Ordinal);
        Assert.Equal(before, Ws.Snapshot());
    }
}
