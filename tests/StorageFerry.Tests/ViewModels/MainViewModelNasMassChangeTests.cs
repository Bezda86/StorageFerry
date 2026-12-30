// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// A mass change of a managed folder in the synchronization to the NAS as the main window runs it (CLAUDE.md, rule 12;
/// docs/rozbor_m4c.md, 3.3): only Sync now asks, the others leave the folder out and the block stays orange, and what a
/// download or an upload has just confirmed is not asked about again. Data only in a temporary folder (CLAUDE.md, rule 8).
/// </summary>
public sealed class MainViewModelNasMassChangeTests : NasWindowTests
{
    private const string Mark = "nová verze ";

    /// <summary>A group with a managed document and folders of photos; everything is downloaded and synced.</summary>
    private SyncStateData SaveFolders(int photos, params string[] folders)
    {
        var settings = SaveGroup(1, "Seznam.ods");
        var state = Store.LoadState(out _);
        foreach (var name in folders)
        {
            var folder = new ManagedFolder { Name = name };
            Group.ManagedFolders.Add(folder);
            foreach (var photo in Photos(photos))
            {
                TempWorkspace.WriteFile(Server(Path.Combine(name, photo)), photo, Saved);
                Baselines.DownloadFolderFile(Group, folder, photo, state);
                TempWorkspace.WriteFile(Nas(name, photo), photo, Saved);
                state.Nas.GetFolder(folder.Id, Nas(name)).Files[photo] = NasFixture.FactsOf(Nas(name, photo));
            }
        }
        settings.AutoSyncToNas = true;
        settings.AutoSyncDelayMinutes = 5;
        Store.SaveSettings(settings);
        Store.SaveState(state);
        return state;
    }

    private static IEnumerable<string> Photos(int count) => Enumerable.Range(1, count).Select(number => $"foto {number:000}.jpg");

    private static void Overwrite(string folder)
    {
        foreach (var path in Directory.GetFiles(folder))
            TempWorkspace.WriteFile(path, Mark + Path.GetFileName(path), Saved.AddHours(1));
    }

    private static int NewVersions(string folder) =>
        Directory.GetFiles(folder).Count(path => File.ReadAllText(path) == Mark + Path.GetFileName(path));

    private static string LeftOut(string folder, int changed, int known) => Format(Strings.Log_NasMassChange, folder, changed, known);

    private string NotCopied(int count) => Format(Strings.Main_NasLastSync_NotCopied, Local(Clock.GetUtcNow()), count);

    [Fact]
    public async Task SyncNow_AsksInTheWindow_AndTheBlockStaysOrangeUntilItIsConfirmed()
    {
        SaveFolders(5, "Originals", "Výkresy");
        Overwrite(Pc("Originals"));
        Overwrite(Pc("Výkresy"));
        var vm = await CreateAndInitializeAsync();
        Dialogs.OnConfirm = (title, message) =>
        {
            Assert.True(Ui.IsRunning);
            Assert.True(vm.IsBusy);
            Assert.Equal(Strings.Main_SyncNas, title);
            return message.Contains("Výkresy", StringComparison.Ordinal);
        };

        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Equal(
            [Format(Strings.MassChange_Question, "Originals", 5, 5, Nas("Originals")), Format(Strings.MassChange_Question, "Výkresy", 5, 5, Nas("Výkresy"))],
            Dialogs.Confirmations);
        Assert.Equal((0, 5), (NewVersions(Nas("Originals")), NewVersions(Nas("Výkresy"))));
        Assert.Contains(LeftOut("Originals", 5, 5), Log(vm));
        Assert.Equal((true, NotCopied(1)), (vm.NasNeedsAttention, vm.NasLastSyncText));

        Dialogs.Confirmations.Clear();
        Dialogs.OnConfirm = (_, _) => true;
        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Single(Dialogs.Confirmations);
        Assert.Equal(5, NewVersions(Nas("Originals")));
        Assert.Equal((false, Format(Strings.Main_NasLastSync, Local(Now))), (vm.NasNeedsAttention, vm.NasLastSyncText));
    }

    [Fact]
    public async Task TheAutomaticOne_NeverAsks_AndLeavesTheFolderOut()
    {
        SaveFolders(5, "Originals");
        Overwrite(Pc("Originals"));
        var vm = await CreateAndInitializeAsync();

        Clock.Advance(TimeSpan.FromMinutes(5));
        await EndOf(vm.LastAutoSync);

        Assert.Empty(Dialogs.Confirmations);
        Assert.Equal(0, NewVersions(Nas("Originals")));
        Assert.Contains(LeftOut("Originals", 5, 5), Log(vm));
        Assert.Equal((true, NotCopied(1)), (vm.NasNeedsAttention, vm.NasLastSyncText));
        Assert.True(File.Exists(Nas("Working", "Seznam.ods")));
    }

    /// <summary>The user confirmed the download of all three hundred files, so the synchronization after it asks nothing.</summary>
    [Fact]
    public async Task AfterAConfirmedDownload_TheFilesAreCopiedWithoutAnotherQuestion()
    {
        const int Count = 300;
        SaveFolders(Count, "Originals");
        Overwrite(Path.Combine(Group.ServerRoot, "Originals"));
        var vm = await CreateAndInitializeAsync();
        Dialogs.OnChooseDownload = window =>
        {
            window.Folders[0].IsSelected = true;
            window.ConfirmCommand.Execute(null);
            return true;
        };

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal([Format(Strings.MassChange_Question, "Originals", Count, Count, Pc("Originals"))], Dialogs.Confirmations);
        Assert.Equal((Count, Count), (NewVersions(Pc("Originals")), NewVersions(Nas("Originals"))));
        Assert.DoesNotContain(LeftOut("Originals", Count, Count), Log(vm));
        Assert.False(vm.NasNeedsAttention);
    }

    /// <summary>With the answer No the server gets nothing and neither does the NAS; after Yes both get everything.</summary>
    [Fact]
    public async Task AfterAnUpload_TheAnswerDecidesAboutTheNasToo()
    {
        SaveFolders(20, "Originals");
        Overwrite(Pc("Originals"));
        TempWorkspace.WriteFile(Pc("Originals", "nová.jpg"), Mark + "nová.jpg", Saved);
        var vm = await CreateAndInitializeAsync();
        Dialogs.OnConfirmUpload = window =>
        {
            window.Folders[0].IsSelected = true;
            window.ConfirmCommand.Execute(null);
            return true;
        };
        Dialogs.OnConfirm = (_, _) => false;

        await vm.UploadCommand.ExecuteAsync();

        // Only the new file went to the server; the NAS waits as a whole.
        Assert.Equal((1, 0), (NewVersions(Path.Combine(Group.ServerRoot, "Originals")), NewVersions(Nas("Originals"))));
        Assert.Equal([Format(Strings.MassChange_Question, "Originals", 20, 20, Path.Combine(Group.ServerRoot, "Originals"))], Dialogs.Confirmations);
        Assert.Contains(LeftOut("Originals", 20, 20), Log(vm));
        Assert.True(vm.NasNeedsAttention);

        Dialogs.Confirmations.Clear();
        Dialogs.OnConfirm = (_, _) => true;
        await vm.UploadCommand.ExecuteAsync();

        Assert.Single(Dialogs.Confirmations);
        Assert.Equal((21, 21), (NewVersions(Path.Combine(Group.ServerRoot, "Originals")), NewVersions(Nas("Originals"))));
        Assert.False(vm.NasNeedsAttention);
    }
}
