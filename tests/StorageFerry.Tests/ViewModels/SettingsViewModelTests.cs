// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>Window Settings of M1b (docs/rozbor_m1b.md, 5); the texts are compared through their keys.</summary>
public sealed class SettingsViewModelTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly SettingsTestServices _services = new();
    private readonly List<SettingsViewModel> _created = [];

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        _ws.Dispose();
    }

    private FakePicker Picker => _services.Picker;

    private FakeFolderProbe Probe => _services.Probe;

    // ---------- Groups ----------

    [Fact]
    public void Groups_AreShownAndTheFirstIsSelected()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", true, "A.ods", "B.ods"), _ws.CreateGroup("Kancelář")));

        Assert.Equal(new[] { "UKÁZKA 1", "Kancelář" }, vm.Groups.Select(g => g.Name));
        Assert.Equal(new[] { 2, 0 }, vm.Groups.Select(g => g.FileCount));
        Assert.Same(vm.Groups[0], vm.SelectedGroup);
        Assert.True(vm.HasSelectedGroup);
        Assert.Equal(TextFormat.Format(Strings.Settings_GroupFoldersSection_Group, "UKÁZKA 1"), vm.GroupFoldersHeader);
        Assert.Equal(TextFormat.Format(Strings.Settings_TrackedFilesSection_Group, "UKÁZKA 1"), vm.TrackedFilesHeader);
    }

    [Fact]
    public void WithoutGroups_NothingIsSelected()
    {
        var vm = Create(new AppSettings());

        Assert.Null(vm.SelectedGroup);
        Assert.True(vm.HasNoGroupSelected);
        Assert.Equal(Strings.Settings_GroupFoldersSection, vm.GroupFoldersHeader);
        Assert.Equal(Strings.Settings_TrackedFilesSection, vm.TrackedFilesHeader);
        Assert.All(vm.Overview.Rows, row => Assert.Equal(FolderState.NotSet, row.State));
        Assert.False(vm.RemoveGroupCommand.CanExecute(null));
        Assert.False(vm.AddFromServerCommand.CanExecute(null));
        Assert.False(vm.AddEmptyCommand.CanExecute(null));
        Assert.False(vm.CheckFoldersCommand.CanExecute(null));
    }

    [Fact]
    public void HeadersFollowTheNameOfTheGroup()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));

        vm.SelectedGroup!.Name = "  ";

        Assert.Equal(TextFormat.Format(Strings.Settings_GroupFoldersSection_Group, Strings.Settings_Error_Unnamed), vm.GroupFoldersHeader);
        Assert.Equal(TextFormat.Format(Strings.Settings_TrackedFilesSection_Group, Strings.Settings_Error_Unnamed), vm.TrackedFilesHeader);
    }

    [Fact]
    public void AddGroup_AddsEmptyGroupSelectsItAndAsksForFocus()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));
        FolderGroupViewModel? focused = null;
        vm.GroupAdded += (_, group) => focused = group;

        vm.AddGroupCommand.Execute(null);

        Assert.Equal(2, vm.Groups.Count);
        var added = vm.Groups[1];
        Assert.Same(added, vm.SelectedGroup);
        Assert.Same(added, focused);
        Assert.Empty(added.Name);
        Assert.Empty(added.ServerRoot);
        Assert.Equal(0, added.FileCount);
    }

    [Fact]
    public void RemoveGroup_WithoutFiles_AsksNothing()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1"), _ws.CreateGroup("Kancelář")));

        vm.RemoveGroupCommand.Execute(null);

        Assert.Equal("Kancelář", Assert.Single(vm.Groups).Name);
        Assert.Same(vm.Groups[0], vm.SelectedGroup);
        Assert.Empty(_services.Dialogs.Confirmations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemoveGroup_WithFiles_AsksFirst(bool answer)
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", true, "A.ods", "B.ods")));
        _services.Dialogs.OnConfirm = (_, _) => answer;

        vm.RemoveGroupCommand.Execute(null);

        Assert.Equal(TextFormat.Format(Strings.Settings_RemoveGroup_Confirm, "UKÁZKA 1", 2), Assert.Single(_services.Dialogs.Confirmations));
        Assert.Equal(answer ? 0 : 1, vm.Groups.Count);
        Assert.Equal(!answer, vm.HasSelectedGroup);
    }

    [Fact]
    public void RemoveGroup_SelectsTheNextOne()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("A"), _ws.CreateGroup("B"), _ws.CreateGroup("C")));
        vm.SelectedGroup = vm.Groups[2];

        vm.RemoveGroupCommand.Execute(null);

        Assert.Equal("B", vm.SelectedGroup!.Name);
    }

    [Fact]
    public void BrowseServerRoot_FillsNameAndRootFoldersFromLastOtherGroup()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("Kancelář"), _ws.CreateGroup("Dílna", withNas: false)));
        vm.AddGroupCommand.Execute(null);
        var chosen = Path.Combine(_ws.Server, "UKÁZKA 1");
        Picker.FolderAnswers.Enqueue(chosen);

        vm.BrowseServerRootCommand.Execute(null);

        var group = vm.SelectedGroup!;
        Assert.Equal(chosen, group.ServerRoot);
        Assert.Equal("UKÁZKA 1", group.Name);
        Assert.Equal(Path.Combine(_ws.Pc, "UKÁZKA 1"), group.PcRoot);
        // Dílna has no root folder on the NAS: the last group that has one is Kancelář.
        Assert.Equal(Path.Combine(_ws.Nas, "UKÁZKA 1"), group.NasRoot);
        Assert.Equal((Strings.Settings_PickServerRoot_Title, _ws.Server), Assert.Single(Picker.Calls));
    }

    [Fact]
    public void BrowseServerRoot_NeverOverwritesFilledFields()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("Kancelář")));
        vm.AddGroupCommand.Execute(null);
        var group = vm.SelectedGroup!;
        group.Name = "Můj sklep";
        group.PcRoot = @"C:\Jinde\Sklep";
        Picker.FolderAnswers.Enqueue(Path.Combine(_ws.Server, "UKÁZKA 1"));

        vm.BrowseServerRootCommand.Execute(null);

        Assert.Equal("Můj sklep", group.Name);
        Assert.Equal(@"C:\Jinde\Sklep", group.PcRoot);
        Assert.Equal(Path.Combine(_ws.Nas, "UKÁZKA 1"), group.NasRoot);
    }

    [Fact]
    public void BrowseServerRoot_WithoutOtherGroup_LeavesPcAndNasEmpty()
    {
        var vm = Create(new AppSettings());
        vm.AddGroupCommand.Execute(null);
        Picker.FolderAnswers.Enqueue(Path.Combine(_ws.Server, "UKÁZKA 1"));

        vm.BrowseServerRootCommand.Execute(null);

        Assert.Equal("UKÁZKA 1", vm.SelectedGroup!.Name);
        Assert.Empty(vm.SelectedGroup.PcRoot);
        Assert.Empty(vm.SelectedGroup.NasRoot);
        Assert.Null(Picker.Calls[0].InitialDirectory);
    }

    [Fact]
    public void BrowseServerRoot_Cancelled_ChangesNothingAndStartsInCurrentValue()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var vm = Create(TempWorkspace.CreateSettings(group));

        vm.BrowseServerRootCommand.Execute(null);

        Assert.Equal(group.ServerRoot, vm.SelectedGroup!.ServerRoot);
        Assert.Equal(group.ServerRoot, Picker.Calls[0].InitialDirectory);
    }

    [Theory]
    [InlineData(FolderPlace.Pc)]
    [InlineData(FolderPlace.Nas)]
    public void BrowseRoot_StartsNextToOtherGroupAndSetsTheFolder(FolderPlace place)
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("Kancelář")));
        vm.AddGroupCommand.Execute(null);
        var parent = place == FolderPlace.Pc ? _ws.Pc : _ws.Nas;
        var chosen = Path.Combine(parent, "UKÁZKA 1");
        Picker.FolderAnswers.Enqueue(chosen);

        (place == FolderPlace.Pc ? vm.BrowsePcRootCommand : vm.BrowseNasRootCommand).Execute(null);

        var title = place == FolderPlace.Pc ? Strings.Settings_PickPcRoot_Title : Strings.Settings_PickNasRoot_Title;
        Assert.Equal((title, parent), Assert.Single(Picker.Calls));
        Assert.Equal(chosen, place == FolderPlace.Pc ? vm.SelectedGroup!.PcRoot : vm.SelectedGroup!.NasRoot);
    }

    // ---------- Overview of the folders ----------

    [Fact]
    public async Task Overview_ShowsAllFoldersWithFullPaths()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var vm = Create(TempWorkspace.CreateSettings(group));
        await vm.Overview.WhenCheckedAsync();

        var server = group.ServerRoot;
        var pc = group.PcRoot;
        var nas = group.NasRoot;
        Assert.Equal(
            new[]
            {
                server, Path.Combine(server, "Backup"),
                pc, Path.Combine(pc, "Current"), Path.Combine(pc, "Working"), Path.Combine(pc, "Backup"), Path.Combine(pc, "Archive"),
                nas, Path.Combine(nas, "Current"), Path.Combine(nas, "Working"), Path.Combine(nas, "Backup"), Path.Combine(nas, "Archive"),
            },
            vm.Overview.Rows.Select(row => row.Path));
        Assert.Equal(
            new[] { Strings.Folder_Place_Server, "", Strings.Folder_Place_Pc, "", "", "", "", Strings.Folder_Place_Nas, "", "", "", "" },
            vm.Overview.Rows.Select(row => row.PlaceText));
        Assert.Equal(Strings.Folder_ServerMain, vm.Overview.ServerMain.FolderText);
        Assert.Equal(Strings.Folder_Root, vm.Overview.PcRoot.FolderText);
        Assert.Equal(Strings.Folder_Archive, vm.Overview.NasArchive.FolderText);
        Assert.All(vm.Overview.Rows, row => Assert.Equal(FolderState.Exists, row.State));
        Assert.Equal(1, Probe.Rounds);
    }

    [Fact]
    public async Task Overview_StatesFromTheChecks()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        Probe.Set(group.ServerRoot, DirectoryState.Missing);
        Probe.Set(Path.Combine(group.ServerRoot, "Backup"), DirectoryState.Unavailable);
        Probe.Set(Path.Combine(group.PcRoot, "Current"), DirectoryState.Missing);
        Probe.Set(Path.Combine(group.PcRoot, "Working"), DirectoryState.Unavailable);
        Probe.Set(group.NasRoot, DirectoryState.Unavailable);

        var vm = Create(TempWorkspace.CreateSettings(group));
        await vm.Overview.WhenCheckedAsync();

        var overview = vm.Overview;
        Assert.Equal(FolderState.Missing, overview.ServerMain.State);
        Assert.Equal(Strings.Folder_State_Missing, overview.ServerMain.StateText);
        Assert.Equal(Strings.Settings_ServerMainMissing_ToolTip, overview.ServerMain.StateToolTip);
        Assert.Equal(TextFormat.Format(Strings.Settings_ServerUnavailable_ToolTip, 5), overview.ServerBackup.StateToolTip);
        Assert.Equal(FolderState.Missing, overview.PcCurrent.State);
        Assert.Null(overview.PcCurrent.StateToolTip);
        Assert.Equal(TextFormat.Format(Strings.Settings_PcUnavailable_ToolTip, 5), overview.PcWorking.StateToolTip);
        Assert.Equal(Strings.Folder_State_Unavailable, overview.NasRoot.StateText);
        Assert.Equal(TextFormat.Format(Strings.Settings_NasUnavailable_ToolTip, 5), overview.NasRoot.StateToolTip);
        Assert.Equal(Strings.Folder_State_Exists, overview.PcRoot.StateText);
        Assert.Null(overview.PcRoot.StateToolTip);
    }

    [Fact]
    public async Task Overview_GroupWithoutNas_ShowsNasNotSet()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", withNas: false)));
        await vm.Overview.WhenCheckedAsync();

        foreach (var row in vm.Overview.Rows.Where(row => row.Place == FolderPlace.Nas))
        {
            Assert.Null(row.Path);
            Assert.Equal(FolderState.NotSet, row.State);
            Assert.Equal(Strings.Folder_State_NotSet, row.StateText);
            Assert.Equal(Strings.Settings_NasRoot_ToolTip, row.StateToolTip);
        }
        Assert.DoesNotContain(Probe.Checked, path => path.StartsWith(_ws.Nas, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Overview_CheckThatHangs_ShowsCheckingAndTheWindowDoesNotWait()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var hanging = Probe.Hang(group.ServerRoot);

        var vm = Create(TempWorkspace.CreateSettings(group));

        Assert.Equal(FolderState.Checking, vm.Overview.ServerMain.State);
        Assert.Equal(Strings.Folder_State_Checking, vm.Overview.ServerMain.StateText);
        hanging.SetResult(DirectoryState.Unavailable);
    }

    [Fact]
    public async Task Overview_ResultOfPreviousGroup_IsDropped()
    {
        var first = _ws.CreateGroup("UKÁZKA 1");
        var second = _ws.CreateGroup("Kancelář");
        var hanging = Probe.Hang(first.ServerRoot);
        var vm = Create(TempWorkspace.CreateSettings(first, second));

        vm.SelectedGroup = vm.Groups[1];
        // The answer for the first group comes only now, after the second group was selected.
        hanging.SetResult(DirectoryState.Missing);
        await vm.Overview.WhenCheckedAsync();

        Assert.Equal(second.ServerRoot, vm.Overview.ServerMain.Path);
        Assert.Equal(FolderState.Exists, vm.Overview.ServerMain.State);
    }

    [Fact]
    public async Task Overview_ChangedRoot_ChecksOnlyItsFoldersAgain()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));
        await vm.Overview.WhenCheckedAsync();
        var newRoot = Path.Combine(_ws.Pc, "Nová");
        Probe.Set(newRoot, DirectoryState.Missing);
        while (Probe.Checked.TryDequeue(out _))
        {
        }

        vm.SelectedGroup!.PcRoot = newRoot;
        await vm.Overview.WhenCheckedAsync();

        Assert.Equal(Path.Combine(newRoot, "Working"), vm.Overview.PcWorking.Path);
        Assert.Equal(FolderState.Missing, vm.Overview.PcRoot.State);
        Assert.Equal(2, Probe.Rounds);
        Assert.Equal(5, Probe.Checked.Count);
        Assert.All(Probe.Checked, path => Assert.StartsWith(newRoot, path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Overview_RootThatIsNotFull_IsNotSet()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));
        // The dispatcher of the tests shows a result on the thread of the check, not on the one of the window: the first
        // round has to be over before the path changes.
        await vm.Overview.WhenCheckedAsync();

        vm.SelectedGroup!.ServerRoot = "Sklep";
        await vm.Overview.WhenCheckedAsync();

        Assert.Equal(FolderState.NotSet, vm.Overview.ServerMain.State);
        Assert.Null(vm.Overview.ServerBackup.Path);
        Assert.Null(vm.Overview.ServerMain.StateToolTip);
    }

    [Fact]
    public async Task Overview_ChangedFolderName_ShowsNewPath()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var vm = Create(TempWorkspace.CreateSettings(group));

        vm.FolderNameWorking = "Rozpracované";
        await vm.Overview.WhenCheckedAsync();

        Assert.Equal(Path.Combine(group.PcRoot, "Rozpracované"), vm.Overview.PcWorking.Path);
        Assert.Equal(Path.Combine(group.NasRoot, "Rozpracované"), vm.Overview.NasWorking.Path);
    }

    [Fact]
    public async Task Overview_TypingWaitsForPauseAndChecksOnce()
    {
        _services.RefreshDelay = TimeSpan.FromMilliseconds(200);
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));
        await vm.Overview.WhenCheckedAsync();

        vm.SelectedGroup!.PcRoot = Path.Combine(_ws.Pc, "N");
        vm.SelectedGroup.PcRoot = Path.Combine(_ws.Pc, "No");
        vm.SelectedGroup.PcRoot = Path.Combine(_ws.Pc, "Nová");

        Assert.Equal(FolderState.Checking, vm.Overview.PcRoot.State);
        Assert.Equal(1, Probe.Rounds);
        await vm.Overview.WhenCheckedAsync();
        Assert.Equal(2, Probe.Rounds);
        Assert.Equal(FolderState.Exists, vm.Overview.PcRoot.State);
    }

    [Fact]
    public async Task CheckAgain_ChecksAllFoldersInNewRound()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        Probe.Set(group.ServerRoot, DirectoryState.Unavailable);
        var vm = Create(TempWorkspace.CreateSettings(group));
        await vm.Overview.WhenCheckedAsync();
        Probe.Set(group.ServerRoot, DirectoryState.Exists);

        vm.CheckFoldersCommand.Execute(null);
        await vm.Overview.WhenCheckedAsync();

        Assert.Equal(FolderState.Exists, vm.Overview.ServerMain.State);
        Assert.Equal(2, Probe.Rounds);
    }

    [Fact]
    public async Task Overview_CreatesNothing()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        Directory.CreateDirectory(group.PcRoot);
        var before = _ws.Snapshot();
        var vm = new SettingsViewModel(
            TempWorkspace.CreateSettings(group),
            _services.Build(() => new ReachabilityCache(TimeSpan.FromSeconds(5))),
            Path.Combine(_ws.AppData, "settings.json"));
        _created.Add(vm);

        await vm.Overview.WhenCheckedAsync();
        vm.CheckFoldersCommand.Execute(null);
        await vm.Overview.WhenCheckedAsync();

        Assert.Equal(before, _ws.Snapshot());
        Assert.Equal(FolderState.Exists, vm.Overview.ServerMain.State);
        Assert.Equal(FolderState.Missing, vm.Overview.ServerBackup.State);
        Assert.Equal(FolderState.Exists, vm.Overview.PcRoot.State);
        Assert.Equal(FolderState.Missing, vm.Overview.PcWorking.State);
        Assert.Equal(FolderState.Missing, vm.Overview.NasRoot.State);
    }

    [Fact]
    public void Dispose_StopsWaitingForResults()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var hanging = Probe.Hang(group.ServerRoot);
        var vm = Create(TempWorkspace.CreateSettings(group));

        vm.Dispose();
        hanging.SetResult(DirectoryState.Missing);

        Assert.Equal(FolderState.Checking, vm.Overview.ServerMain.State);
    }

    // ---------- Managed files ----------

    [Fact]
    public void AddFromServer_StartsInMainFolderAndAddsFiles()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods");
        var vm = Create(TempWorkspace.CreateSettings(group));
        Picker.FileAnswers.Enqueue([Path.Combine(group.ServerRoot, "Seznam nářadí.ods"), Path.Combine(group.ServerRoot, "Evidence klíčů.xlsx")]);

        vm.AddFromServerCommand.Execute(null);

        Assert.Equal((Strings.Settings_PickServerFiles_Title, group.ServerRoot), Assert.Single(Picker.Calls));
        var files = vm.SelectedGroup!.Files;
        Assert.Equal(new[] { "Seznam", "Seznam nářadí", "Evidence klíčů" }, files.Select(f => f.DisplayName));
        Assert.Equal("Evidence klíčů.xlsx", files[2].FileName);
        Assert.True(files[2].IsActive);
        Assert.Same(files[2], vm.SelectedFile);
        Assert.False(vm.HasErrors);
    }

    [Fact]
    public void AddFromServer_FileOutsideMainFolder_IsNotAdded()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var vm = Create(TempWorkspace.CreateSettings(group));
        var outside = Path.Combine(group.ServerRoot, "Podsložka", "Soubor.ods");
        Picker.FileAnswers.Enqueue([outside, Path.Combine(group.ServerRoot, "Seznam.ods")]);

        vm.AddFromServerCommand.Execute(null);

        Assert.Equal("Seznam.ods", Assert.Single(vm.SelectedGroup!.Files).FileName);
        Assert.Equal(TextFormat.Format(Strings.Settings_Error_FileNotInServerRoot, outside, group.ServerRoot), vm.ErrorText);
    }

    [Fact]
    public void AddFromServer_SameFileTwice_IsAddedOnce()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var vm = Create(TempWorkspace.CreateSettings(group));
        Picker.FileAnswers.Enqueue([Path.Combine(group.ServerRoot, "Seznam.ods")]);
        Picker.FileAnswers.Enqueue([Path.Combine(group.ServerRoot, "SEZNAM.ODS")]);

        vm.AddFromServerCommand.Execute(null);
        vm.AddFromServerCommand.Execute(null);

        Assert.Single(vm.SelectedGroup!.Files);
    }

    [Fact]
    public void AddFromServer_WithoutMainFolder_ShowsErrorWithoutDialog()
    {
        var vm = Create(new AppSettings());
        vm.AddGroupCommand.Execute(null);

        vm.AddFromServerCommand.Execute(null);

        Assert.Equal(Strings.Settings_Error_ServerRootFirst, vm.ErrorText);
        Assert.Empty(Picker.Calls);
    }

    [Fact]
    public void AddEmpty_AddsActiveRowSelectsItAndAsksForEditing()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));
        TrackedFileRowViewModel? edited = null;
        vm.EmptyFileAdded += (_, file) => edited = file;

        vm.AddEmptyCommand.Execute(null);

        var row = Assert.Single(vm.SelectedGroup!.Files);
        Assert.True(row.IsActive);
        Assert.Empty(row.FileName);
        Assert.Same(row, vm.SelectedFile);
        Assert.Same(row, edited);
        Assert.Equal(1, vm.SelectedGroup.FileCount);
    }

    [Fact]
    public void AddFromServer_DoesNotAskForEditing()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var vm = Create(TempWorkspace.CreateSettings(group));
        Picker.FileAnswers.Enqueue([Path.Combine(group.ServerRoot, "Seznam.ods")]);
        var asked = false;
        vm.EmptyFileAdded += (_, _) => asked = true;

        vm.AddFromServerCommand.Execute(null);

        Assert.Single(vm.SelectedGroup!.Files);
        Assert.False(asked);
    }

    [Fact]
    public void Remove_RemovesSelectedRowWithoutQuestion()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", true, "A.ods", "B.ods")));
        Assert.False(vm.RemoveCommand.CanExecute(null));
        vm.SelectedFile = vm.SelectedGroup!.Files[0];

        vm.RemoveCommand.Execute(null);

        var remaining = Assert.Single(vm.SelectedGroup.Files);
        Assert.Equal("B", remaining.DisplayName);
        Assert.Same(remaining, vm.SelectedFile);
        Assert.Empty(_services.Dialogs.Confirmations);
    }

    [Fact]
    public void OtherGroup_ClearsSelectedFile()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", true, "A.ods"), _ws.CreateGroup("Kancelář")));
        vm.SelectedFile = vm.SelectedGroup!.Files[0];

        vm.SelectedGroup = vm.Groups[1];

        Assert.Null(vm.SelectedFile);
        Assert.False(vm.RemoveCommand.CanExecute(null));
    }

    // ---------- Managed folders (docs/rozbor_m3b.md, 3.2 and 3.4) ----------

    [Fact]
    public void ManagedFolders_AreShownWithTheirCountAndTheFirstIsSelected()
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals", "Nabídky");
        var vm = Create(TempWorkspace.CreateSettings(group, _ws.CreateGroup("Kancelář")));

        Assert.Equal(new[] { "Originals", "Nabídky" }, vm.SelectedGroup!.ManagedFolders.Select(f => f.Name));
        Assert.Equal(new[] { 2, 0 }, vm.Groups.Select(g => g.ManagedFolderCount));
        Assert.Same(vm.SelectedGroup.ManagedFolders[0], vm.SelectedManagedFolder);
        Assert.True(vm.HasSelectedManagedFolder);
        Assert.Equal(TextFormat.Format(Strings.Settings_ManagedFoldersSection_Group, "UKÁZKA 1"), vm.ManagedFoldersHeader);
        Assert.Equal(TextFormat.Format(Strings.Settings_ManagedFolderOverview, "Originals"), vm.ManagedFolderOverviewHeader);

        vm.SelectedGroup = vm.Groups[1];

        Assert.Null(vm.SelectedManagedFolder);
        Assert.True(vm.HasNoManagedFolderSelected);
        Assert.Equal(string.Empty, vm.ManagedFolderOverviewHeader);
        Assert.False(vm.RemoveManagedFolderCommand.CanExecute(null));
        Assert.False(vm.CheckManagedFolderCommand.CanExecute(null));
        Assert.All(vm.ManagedFolderOverview.Rows, row => Assert.Null(row.Path));
    }

    [Fact]
    public void ManagedFolders_WithoutGroup_NothingCanBeAdded()
    {
        var vm = Create(new AppSettings());

        Assert.Equal(Strings.Settings_ManagedFoldersSection, vm.ManagedFoldersHeader);
        Assert.False(vm.AddManagedFolderCommand.CanExecute(null));
        Assert.False(vm.AddEmptyManagedFolderCommand.CanExecute(null));
        Assert.False(vm.RemoveManagedFolderCommand.CanExecute(null));
    }

    [Fact]
    public void ManagedFolders_HeadersFollowTheNames()
    {
        var vm = Create(TempWorkspace.CreateSettings(WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals")));
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.SelectedGroup!.Name = "Sklep";
        vm.SelectedManagedFolder!.Name = " Fotky ";

        Assert.Equal(TextFormat.Format(Strings.Settings_ManagedFoldersSection_Group, "Sklep"), vm.ManagedFoldersHeader);
        Assert.Equal(TextFormat.Format(Strings.Settings_ManagedFolderOverview, "Fotky"), vm.ManagedFolderOverviewHeader);
        Assert.Contains(nameof(SettingsViewModel.ManagedFoldersHeader), changed);
        Assert.Contains(nameof(SettingsViewModel.ManagedFolderOverviewHeader), changed);
    }

    [Fact]
    public void AddManagedFolder_StartsInMainFolderAndAddsTheFolder()
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Nabídky");
        var vm = Create(TempWorkspace.CreateSettings(group));
        var asked = false;
        vm.EmptyManagedFolderAdded += (_, _) => asked = true;
        Picker.FolderAnswers.Enqueue(Path.Combine(group.ServerRoot, "Originals") + Path.DirectorySeparatorChar);

        vm.AddManagedFolderCommand.Execute(null);

        Assert.Equal((TextFormat.Format(Strings.Settings_PickManagedFolder_Title, "UKÁZKA 1"), group.ServerRoot), Assert.Single(Picker.Calls));
        var folders = vm.SelectedGroup!.ManagedFolders;
        Assert.Equal(new[] { "Nabídky", "Originals" }, folders.Select(f => f.Name));
        Assert.Same(folders[1], vm.SelectedManagedFolder);
        Assert.Equal(2, vm.SelectedGroup.ManagedFolderCount);
        Assert.False(vm.HasErrors);
        Assert.False(asked);
    }

    public static TheoryData<string> FoldersNotDirectlyInMainFolder => new()
    {
        Path.Combine("UKÁZKA 1", "Originals", "2026"),
        Path.Combine("Kancelář", "Originals"),
        "UKÁZKA 1",
    };

    [Theory]
    [MemberData(nameof(FoldersNotDirectlyInMainFolder))]
    public void AddManagedFolder_FolderNotDirectlyInMainFolder_IsNotAdded(string relative)
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var vm = Create(TempWorkspace.CreateSettings(group));
        var chosen = Path.Combine(_ws.Server, relative);
        Picker.FolderAnswers.Enqueue(chosen);

        vm.AddManagedFolderCommand.Execute(null);

        Assert.Empty(vm.SelectedGroup!.ManagedFolders);
        Assert.Equal(TextFormat.Format(Strings.Settings_Error_FolderNotInServerRoot, chosen, group.ServerRoot), vm.ErrorText);
    }

    [Fact]
    public void AddManagedFolder_FolderAlreadyInList_IsOnlySelected()
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals", "Nabídky");
        var vm = Create(TempWorkspace.CreateSettings(group));
        Picker.FolderAnswers.Enqueue(Path.Combine(group.ServerRoot, "NABÍDKY"));

        vm.AddManagedFolderCommand.Execute(null);

        Assert.Equal(2, vm.SelectedGroup!.ManagedFolderCount);
        Assert.Same(vm.SelectedGroup.ManagedFolders[1], vm.SelectedManagedFolder);
        Assert.False(vm.HasErrors);
    }

    [Fact]
    public void AddManagedFolder_Cancelled_AddsNothing()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));

        vm.AddManagedFolderCommand.Execute(null);

        Assert.Single(Picker.Calls);
        Assert.Empty(vm.SelectedGroup!.ManagedFolders);
        Assert.False(vm.HasErrors);
    }

    [Fact]
    public void AddManagedFolder_WithoutMainFolder_ShowsErrorWithoutDialog()
    {
        var vm = Create(new AppSettings());
        vm.AddGroupCommand.Execute(null);

        vm.AddManagedFolderCommand.Execute(null);

        Assert.Equal(Strings.Settings_Error_ServerRootFirst, vm.ErrorText);
        Assert.Empty(Picker.Calls);
    }

    [Fact]
    public void AddEmptyManagedFolder_AddsRowSelectsItAndAsksForEditing()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));
        ManagedFolderSettingsRow? edited = null;
        vm.EmptyManagedFolderAdded += (_, folder) => edited = folder;

        vm.AddEmptyManagedFolderCommand.Execute(null);

        var row = Assert.Single(vm.SelectedGroup!.ManagedFolders);
        Assert.Empty(row.Name);
        Assert.Same(row, vm.SelectedManagedFolder);
        Assert.Same(row, edited);
        Assert.Equal(1, vm.SelectedGroup.ManagedFolderCount);
        Assert.Equal(TextFormat.Format(Strings.Settings_ManagedFolderOverview, Strings.Settings_Error_Unnamed), vm.ManagedFolderOverviewHeader);
        Assert.All(vm.ManagedFolderOverview.Rows, overviewRow => Assert.Null(overviewRow.Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemoveManagedFolder_AsksFirstAndDeletesNothing(bool answer)
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals", "Nabídky");
        Directory.CreateDirectory(Path.Combine(group.ServerRoot, "Originals"));
        var vm = Create(TempWorkspace.CreateSettings(group));
        _services.Dialogs.OnConfirm = (_, _) => answer;
        var before = _ws.Snapshot();

        vm.RemoveManagedFolderCommand.Execute(null);

        Assert.Equal(TextFormat.Format(Strings.Settings_RemoveManagedFolder_Question, "Originals"), Assert.Single(_services.Dialogs.Confirmations));
        Assert.Equal(answer ? new[] { "Nabídky" } : new[] { "Originals", "Nabídky" }, vm.SelectedGroup!.ManagedFolders.Select(f => f.Name));
        Assert.Equal(answer ? "Nabídky" : "Originals", vm.SelectedManagedFolder!.Name);
        Assert.Equal(before, _ws.Snapshot());
    }

    [Fact]
    public void RemoveManagedFolder_TheLast_LeavesNothingSelected()
    {
        var vm = Create(TempWorkspace.CreateSettings(WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals")));

        vm.RemoveManagedFolderCommand.Execute(null);

        Assert.Empty(vm.SelectedGroup!.ManagedFolders);
        Assert.Null(vm.SelectedManagedFolder);
        Assert.False(vm.RemoveManagedFolderCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemoveGroup_WithManagedFolders_AsksFirst(bool answer)
    {
        var vm = Create(TempWorkspace.CreateSettings(WithFolders(_ws.CreateGroup("UKÁZKA 1", true, "A.ods"), "Originals", "Nabídky")));
        _services.Dialogs.OnConfirm = (_, _) => answer;

        vm.RemoveGroupCommand.Execute(null);

        Assert.Equal(TextFormat.Format(Strings.Settings_RemoveGroup_ConfirmFolders, "UKÁZKA 1", 1, 2), Assert.Single(_services.Dialogs.Confirmations));
        Assert.Equal(answer ? 0 : 1, vm.Groups.Count);
    }

    [Fact]
    public async Task ManagedFolderOverview_ShowsTheFolderOnServerPcAndNas()
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals");
        Probe.Set(Path.Combine(group.ServerRoot, "Originals"), DirectoryState.Missing);
        Probe.Set(Path.Combine(group.PcRoot, "Originals"), DirectoryState.Missing);

        var vm = Create(TempWorkspace.CreateSettings(group));
        await vm.ManagedFolderOverview.WhenCheckedAsync();

        var overview = vm.ManagedFolderOverview;
        Assert.Equal(
            new[] { Path.Combine(group.ServerRoot, "Originals"), Path.Combine(group.PcRoot, "Originals"), Path.Combine(group.NasRoot, "Originals") },
            overview.Rows.Select(row => row.Path));
        Assert.Equal(new[] { Strings.Folder_Place_Server, Strings.Folder_Place_Pc, Strings.Folder_Place_Nas }, overview.Rows.Select(row => row.PlaceText));
        Assert.Equal(FolderState.Missing, overview.Server.State);
        Assert.Equal(Strings.Settings_ManagedFolderMissing_ToolTip, overview.Server.StateToolTip);
        Assert.Equal(FolderState.Missing, overview.Pc.State);
        Assert.Null(overview.Pc.StateToolTip);
        Assert.Equal(FolderState.Exists, overview.Nas.State);
        Assert.Equal(Strings.Settings_ManagedFolderOverview_Hint, vm.ManagedFolderHint);
        Assert.True(vm.CheckManagedFolderCommand.CanExecute(null));
    }

    [Fact]
    public async Task ManagedFolderOverview_OtherSelectedFolder_IsChecked()
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals", "Nabídky");
        var vm = Create(TempWorkspace.CreateSettings(group));
        await vm.ManagedFolderOverview.WhenCheckedAsync();

        vm.SelectedManagedFolder = vm.SelectedGroup!.ManagedFolders[1];
        await vm.ManagedFolderOverview.WhenCheckedAsync();

        Assert.Equal(Path.Combine(group.ServerRoot, "Nabídky"), vm.ManagedFolderOverview.Server.Path);
        Assert.Equal(FolderState.Exists, vm.ManagedFolderOverview.Server.State);
        Assert.Contains(Path.Combine(group.PcRoot, "Nabídky"), Probe.Checked);
    }

    [Fact]
    public async Task ManagedFolderOverview_TypedName_ChecksTheNewPath()
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals");
        var vm = Create(TempWorkspace.CreateSettings(group));
        await vm.ManagedFolderOverview.WhenCheckedAsync();
        Probe.Set(Path.Combine(group.ServerRoot, "Fotky"), DirectoryState.Missing);

        vm.SelectedManagedFolder!.Name = "Fotky";
        await vm.ManagedFolderOverview.WhenCheckedAsync();

        Assert.Equal(Path.Combine(group.ServerRoot, "Fotky"), vm.ManagedFolderOverview.Server.Path);
        Assert.Equal(FolderState.Missing, vm.ManagedFolderOverview.Server.State);
    }

    [Fact]
    public async Task ManagedFolderOverview_ChangedRootOfGroup_ChecksTheNewPath()
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals");
        var vm = Create(TempWorkspace.CreateSettings(group));
        await vm.ManagedFolderOverview.WhenCheckedAsync();
        var newRoot = Path.Combine(_ws.Pc, "Jinde");

        vm.SelectedGroup!.PcRoot = newRoot;
        await vm.ManagedFolderOverview.WhenCheckedAsync();

        Assert.Equal(Path.Combine(newRoot, "Originals"), vm.ManagedFolderOverview.Pc.Path);
        Assert.Contains(Path.Combine(newRoot, "Originals"), Probe.Checked);
    }

    [Fact]
    public async Task ManagedFolderOverview_CheckAgain_ChecksAllThreeFolders()
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals");
        var vm = Create(TempWorkspace.CreateSettings(group));
        await vm.ManagedFolderOverview.WhenCheckedAsync();
        await vm.Overview.WhenCheckedAsync();
        while (Probe.Checked.TryDequeue(out _))
        {
        }

        vm.CheckManagedFolderCommand.Execute(null);
        await vm.ManagedFolderOverview.WhenCheckedAsync();

        Assert.Equal(
            new[] { Path.Combine(group.NasRoot, "Originals"), Path.Combine(group.PcRoot, "Originals"), Path.Combine(group.ServerRoot, "Originals") },
            Probe.Checked.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ManagedFolderOverview_TemporaryMode_ShowsTheFolderOnNasAndHidesTheMirror()
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals");
        var vm = Create(TempWorkspace.CreateSettings(group));
        // Both overviews check the NAS at the start; their checks must be over before the list is emptied.
        await vm.ManagedFolderOverview.WhenCheckedAsync();
        await vm.Overview.WhenCheckedAsync();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        while (Probe.Checked.TryDequeue(out _))
        {
        }

        vm.WorkingFoldersOnNas = true;
        await vm.ManagedFolderOverview.WhenCheckedAsync();
        await vm.Overview.WhenCheckedAsync();

        var overview = vm.ManagedFolderOverview;
        Assert.Equal(Strings.Folder_Place_Nas, overview.Pc.PlaceText);
        Assert.Equal(Path.Combine(group.PcRoot, "Originals"), overview.Pc.Path);
        Assert.Null(overview.Nas.Path);
        Assert.False(vm.ShowsNasMirror);
        Assert.DoesNotContain(Probe.Checked, path => path.StartsWith(_ws.Nas, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Strings.Settings_ManagedFolderOverview_HintOnNas, vm.ManagedFolderHint);
        Assert.Contains(nameof(SettingsViewModel.ManagedFolderHint), changed);
    }

    [Fact]
    public void Save_KeepsManagedFoldersWithTrimmedNamesAndTheirIds()
    {
        var group = WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals");
        var vm = Create(TempWorkspace.CreateSettings(group));
        vm.SelectedManagedFolder!.Name = " Fotky ";
        vm.AddEmptyManagedFolderCommand.Execute(null);
        vm.SelectedManagedFolder!.Name = "Nabídky";

        vm.SaveCommand.Execute(null);

        Assert.False(vm.HasErrors);
        var saved = Assert.Single(vm.Result!.Groups).ManagedFolders;
        Assert.Equal(new[] { "Fotky", "Nabídky" }, saved.Select(f => f.Name));
        Assert.Equal(group.ManagedFolders[0].Id, saved[0].Id);
        Assert.NotEqual(Guid.Empty, saved[1].Id);
        Assert.NotEqual(saved[0].Id, saved[1].Id);
    }

    [Fact]
    public void Save_InvalidManagedFolder_ShowsErrorAndStaysOpen()
    {
        var vm = Create(TempWorkspace.CreateSettings(WithFolders(_ws.CreateGroup("UKÁZKA 1"), "Originals")));
        vm.AddEmptyManagedFolderCommand.Execute(null);

        vm.SaveCommand.Execute(null);

        Assert.Null(vm.Result);
        Assert.Equal(TextFormat.Format(Strings.Settings_Error_ManagedFolderEmpty, "UKÁZKA 1"), vm.ErrorText);
    }

    // ---------- Folder names ----------

    [Fact]
    public void FolderNames_BeforeFirstSave_FollowTheChosenLanguage()
    {
        var vm = Create(new AppSettings());
        Assert.Equal("Current", vm.FolderNameCurrent);

        vm.Languages[2].IsSelected = true;

        Assert.Equal(new[] { "Záloha", "Aktuální", "Pracovní", "Záloha", "Archiv" }, Names(vm));
        vm.SaveCommand.Execute(null);
        Assert.Equal("Aktuální", vm.Result!.FolderNames!.Current);
        Assert.Equal("cs", vm.Result.Language);
    }

    [Fact]
    public void FolderNames_ChangedByUser_NoLongerFollowTheLanguage()
    {
        var vm = Create(new AppSettings());

        vm.FolderNameWorking = "Rozpracované";
        vm.Languages[1].IsSelected = true;

        Assert.Equal(new[] { "Backup", "Current", "Rozpracované", "Backup", "Archive" }, Names(vm));
    }

    [Fact]
    public void FolderNames_Saved_DoNotFollowTheLanguage()
    {
        var vm = Create(new AppSettings { FolderNames = FolderNames.Defaults(AppLanguage.Czech) });

        vm.Languages[0].IsSelected = true;

        Assert.Equal("Aktuální", vm.FolderNameCurrent);
    }

    // ---------- Save ----------

    [Fact]
    public void Save_ValidSettings_ReturnsTrimmedResultAndCloses()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods");
        var vm = Create(TempWorkspace.CreateSettings(group));
        var row = vm.SelectedGroup!;
        row.Name = "  UKÁZKA 1 ";
        row.PcRoot = $" {group.PcRoot} ";
        row.Files[0].DisplayName = " Seznam ";
        row.Files[0].FileName = " Seznam.ods ";
        vm.FolderNameArchive = " Archiv ";
        vm.AutoSyncToNas = true;
        vm.AutoSyncDelayText = " 10 ";
        bool? closed = null;
        vm.CloseRequested += (_, ok) => closed = ok;

        vm.SaveCommand.Execute(null);

        Assert.True(closed);
        Assert.False(vm.HasErrors);
        var result = vm.Result!;
        Assert.Equal(AppSettings.CurrentSchemaVersion, result.SchemaVersion);
        var saved = Assert.Single(result.Groups);
        Assert.Equal(group.Id, saved.Id);
        Assert.Equal("UKÁZKA 1", saved.Name);
        Assert.Equal(group.PcRoot, saved.PcRoot);
        Assert.Equal(group.Files[0].Id, saved.Files[0].Id);
        Assert.Equal("Seznam", saved.Files[0].DisplayName);
        Assert.Equal("Seznam.ods", saved.Files[0].FileName);
        Assert.Equal("Archiv", result.FolderNames!.Archive);
        Assert.True(result.AutoSyncToNas);
        Assert.Equal(10, result.AutoSyncDelayMinutes);
    }

    [Fact]
    public void Save_InvalidSettings_ShowsErrorsAndStaysOpen()
    {
        var vm = Create(new AppSettings());
        vm.AddGroupCommand.Execute(null);
        bool? closed = null;
        vm.CloseRequested += (_, ok) => closed = ok;

        vm.SaveCommand.Execute(null);

        Assert.Null(closed);
        Assert.Null(vm.Result);
        Assert.True(vm.HasErrors);
        Assert.Contains(TextFormat.Format(Strings.Settings_Error_GroupNameMissing, 1), vm.ErrorText);
        Assert.Contains(TextFormat.Format(Strings.Settings_Error_ServerRootNotFull, Strings.Settings_Error_Unnamed), vm.ErrorText);
    }

    [Fact]
    public void Save_PcRootOnNetworkDrive_ShowsError()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));
        vm.SelectedGroup!.PcRoot = @"N:\Úkoly\UKÁZKA 1";

        vm.SaveCommand.Execute(null);

        Assert.Equal(TextFormat.Format(Strings.Settings_Error_PcRootOnNetwork, "UKÁZKA 1", @"N:\Úkoly\UKÁZKA 1"), vm.ErrorText);
    }

    /// <summary>
    /// An update or uninstalling would delete files in the folder of the application, so no folder of a group may lie there
    /// (docs/rozbor_m5.md, 2.4).
    /// </summary>
    [Fact]
    public void Save_FolderInTheFolderOfTheApplication_ShowsError()
    {
        var program = Path.Combine(_ws.Root, "StorageFerry");
        foreach (var name in new[] { "Update.exe", @"current\sq.version", @"current\StorageFerry.exe" })
            TempWorkspace.WriteFile(Path.Combine(program, name), "Velopack");
        _services.ProgramFolder = ProgramFolder.Of(Path.Combine(program, "current", "StorageFerry.exe"), new FakeDriveLookup());
        Assert.Equal(program, _services.ProgramFolder.Root);

        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));
        var group = vm.SelectedGroup!;
        var (server, pc, nas) = (group.ServerRoot, group.PcRoot, group.NasRoot);
        foreach (var (folder, set) in new (string, Action<string>)[]
        {
            (Path.Combine(program, "firma"), path => group.ServerRoot = path),
            (Path.Combine(program, "current", "UKÁZKA 1"), path => group.PcRoot = path),
            (Path.Combine(program, "NAS"), path => group.NasRoot = path),
        })
        {
            (group.ServerRoot, group.PcRoot, group.NasRoot) = (server, pc, nas);
            set(folder);
            vm.SaveCommand.Execute(null);
            Assert.Equal(TextFormat.Format(Strings.Settings_Error_FolderInProgram, "UKÁZKA 1", folder), vm.ErrorText);
            Assert.Null(vm.Result);
        }

        (group.ServerRoot, group.PcRoot, group.NasRoot) = (server, pc, nas);
        vm.SaveCommand.Execute(null);
        Assert.NotNull(vm.Result);
    }

    [Fact]
    public void Save_NonNumericDelay_ShowsError()
    {
        var vm = Create(new AppSettings());
        vm.AutoSyncDelayText = "5,5";

        vm.SaveCommand.Execute(null);

        Assert.Equal(Strings.Settings_Error_AutoSyncDelayNotNumber, vm.ErrorText);
    }

    [Fact]
    public void Save_DoesNotChangeTheGivenSettings()
    {
        var settings = TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1", true, "Seznam.ods"));
        var vm = Create(settings);
        vm.SelectedGroup!.Name = "Jiná";
        vm.SelectedGroup.Files[0].IsActive = false;

        vm.SaveCommand.Execute(null);

        Assert.Equal("UKÁZKA 1", settings.Groups[0].Name);
        Assert.True(settings.Groups[0].Files[0].IsActive);
        Assert.Null(settings.FolderNames);
        Assert.False(vm.Result!.Groups[0].Files[0].IsActive);
    }

    [Fact]
    public void Cancel_ClosesWithoutResult()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));
        bool? closed = null;
        vm.CloseRequested += (_, ok) => closed = ok;

        vm.CancelCommand.Execute(null);

        Assert.False(closed);
        Assert.Null(vm.Result);
    }

    [Fact]
    public void Languages_OfferAllThreeWithSavedOneSelected()
    {
        var vm = Create(new AppSettings { Language = "cs" });

        Assert.Equal(new[] { Strings.Language_English, Strings.Language_German, Strings.Language_Czech }, vm.Languages.Select(l => l.Name));
        Assert.Equal(new[] { false, false, true }, vm.Languages.Select(l => l.IsSelected));
        Assert.Same(AppLanguage.Czech, vm.SelectedLanguage);
    }

    [Fact]
    public void Languages_SelectingOtherOne_DeselectsTheRestAndIsSaved()
    {
        var vm = Create(new AppSettings());

        vm.Languages[1].IsSelected = true;
        vm.SaveCommand.Execute(null);

        Assert.Equal(new[] { false, true, false }, vm.Languages.Select(l => l.IsSelected));
        Assert.Equal("de", vm.Result!.Language);
    }

    [Theory]
    [InlineData("fr")]
    [InlineData("")]
    public void Languages_UnknownSavedCode_SelectsEnglish(string code)
    {
        var vm = Create(new AppSettings { Language = code });

        Assert.Same(AppLanguage.English, vm.SelectedLanguage);
        Assert.True(vm.Languages[0].IsSelected);
    }

    [Fact]
    public void ErrorOfFailedSave_IsShownWhenTheWindowOpensAgain()
    {
        var vm = new SettingsViewModel(new AppSettings(), _services.Build(), Path.Combine(_ws.AppData, "settings.json"), "Disk is full.");
        _created.Add(vm);

        Assert.True(vm.HasErrors);
        Assert.Equal("Disk is full.", vm.ErrorText);
    }

    [Fact]
    public void SavedToText_ShowsPathOfSettingsFile()
    {
        var path = Path.Combine(_ws.AppData, "settings.json");

        var vm = Create(new AppSettings());

        Assert.Equal(TextFormat.Format(Strings.Settings_SavedTo, path), vm.SavedToText);
        Assert.Equal(path, vm.SettingsFilePath);
        Assert.False(vm.HasErrors);
    }

    // ---------- Temporary mode: the working folders on the NAS (docs/rozbor_m1c.md, 4) ----------

    [Fact]
    public void TemporaryMode_IsReadAndSaved()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", withNas: false);
        group.PcRoot = @"N:\Úkoly\UKÁZKA 1";
        var settings = TempWorkspace.CreateSettings(group);
        settings.WorkingFoldersOnNas = true;
        var vm = Create(settings);

        Assert.True(vm.WorkingFoldersOnNas);
        vm.SaveCommand.Execute(null);

        Assert.False(vm.HasErrors);
        Assert.True(vm.Result!.WorkingFoldersOnNas);
        Assert.Equal(@"N:\Úkoly\UKÁZKA 1", vm.Result.Groups[0].PcRoot);
    }

    // ---------- Updates (docs/rozbor_m5.md, 6.2) ----------

    /// <summary>On by default; the check box is saved with the other settings.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CheckForUpdates_IsSaved(bool before)
    {
        Assert.True(new AppSettings().CheckForUpdates);
        var vm = Create(new AppSettings { CheckForUpdates = before });
        Assert.Equal(before, vm.CheckForUpdates);

        vm.CheckForUpdates = !before;
        vm.SaveCommand.Execute(null);

        Assert.Equal(!before, vm.Result!.CheckForUpdates);
    }

    /// <summary>A copy that cannot be updated: the block says why, and the check box keeps what was saved.</summary>
    [Fact]
    public void WhereItCannotBeUpdated_TheBlockSaysWhy()
    {
        var vm = Create(new AppSettings());

        Assert.False(vm.Updates.IsAvailable);
        Assert.False(vm.Updates.CheckNowCommand.CanExecute(null));
        Assert.Equal(Strings.Update_NotPackaged, vm.Updates.Text);
        Assert.False(vm.Updates.IsProblem);
        Assert.Equal(TextFormat.Format(Strings.Settings_CheckForUpdates_Hint, Strings.App_Name), vm.CheckForUpdatesHint);
        vm.SaveCommand.Execute(null);
        Assert.True(vm.Result!.CheckForUpdates);
    }

    [Fact]
    public void TemporaryMode_SwitchingChangesNoFieldAndSaveReportsWhatTheModeDoesNotUse()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var vm = Create(TempWorkspace.CreateSettings(group));
        vm.AutoSyncToNas = true;

        vm.WorkingFoldersOnNas = true;

        Assert.Equal(group.NasRoot, vm.SelectedGroup!.NasRoot);
        Assert.True(vm.AutoSyncToNas);
        vm.SaveCommand.Execute(null);
        Assert.Null(vm.Result);
        Assert.Equal(
            string.Join(Environment.NewLine,
                TextFormat.Format(Strings.Settings_Error_NasRootInTemporaryMode, "UKÁZKA 1", group.NasRoot),
                Strings.Settings_Error_AutoSyncInTemporaryMode),
            vm.ErrorText);
    }

    [Fact]
    public async Task TemporaryMode_OverviewShowsWorkingFoldersOnNasAndTheRowMirror()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var vm = Create(TempWorkspace.CreateSettings(group));
        await vm.Overview.WhenCheckedAsync();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Overview.PcRoot.PropertyChanged += (_, e) => changed.Add("PcRoot." + e.PropertyName);

        vm.WorkingFoldersOnNas = true;
        await vm.Overview.WhenCheckedAsync();

        var overview = vm.Overview;
        Assert.Equal(Strings.Folder_Place_Nas, overview.PcRoot.PlaceText);
        Assert.Equal(FolderPlace.Nas, overview.PcWorking.ShownPlace);
        Assert.Equal(Path.Combine(group.PcRoot, "Working"), overview.PcWorking.Path);
        Assert.Contains("PcRoot." + nameof(FolderRowViewModel.PlaceText), changed);
        Assert.False(vm.ShowsNasMirror);
        Assert.True(vm.ShowsMirrorRow);
        Assert.All(overview.Rows.Where(row => row.Place == FolderPlace.Nas), row => Assert.Null(row.Path));
        Assert.Equal(Strings.Folder_NasMirror, overview.NasMirror.FolderText);
        Assert.Equal(FolderState.NotUsed, overview.NasMirror.State);
        Assert.Equal(Strings.Folder_State_NotUsed, overview.NasMirror.StateText);
        Assert.Equal(Strings.Settings_NasMirror_ToolTip, overview.NasMirror.StateToolTip);
        Assert.Equal(Strings.Settings_GroupFoldersSection_HintOnNas, vm.FolderHint);
        Assert.Equal(Strings.Settings_BrowseWorkingRoot_ToolTip, vm.BrowsePcRootToolTip);
        Assert.Contains(nameof(SettingsViewModel.ShowsNasMirror), changed);
        Assert.Contains(nameof(SettingsViewModel.FolderHint), changed);
    }

    [Fact]
    public async Task TemporaryMode_TheNasAsMirrorIsNotChecked()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var settings = TempWorkspace.CreateSettings(group);
        settings.WorkingFoldersOnNas = true;

        var vm = Create(settings);
        await vm.Overview.WhenCheckedAsync();

        Assert.DoesNotContain(Probe.Checked, path => path.StartsWith(_ws.Nas, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Path.Combine(group.PcRoot, "Working"), Probe.Checked);
        Assert.Equal(Strings.Folder_Place_Nas, vm.Overview.PcRoot.PlaceText);
    }

    [Fact]
    public async Task TemporaryMode_SwitchedOff_ShowsAndChecksTheNasAgain()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        var settings = TempWorkspace.CreateSettings(group);
        settings.WorkingFoldersOnNas = true;
        var vm = Create(settings);
        await vm.Overview.WhenCheckedAsync();

        vm.WorkingFoldersOnNas = false;
        await vm.Overview.WhenCheckedAsync();

        Assert.Equal(Strings.Folder_Place_Pc, vm.Overview.PcRoot.PlaceText);
        Assert.Equal(group.NasRoot, vm.Overview.NasRoot.Path);
        Assert.Equal(FolderState.Exists, vm.Overview.NasArchive.State);
        Assert.Contains(Path.Combine(group.NasRoot, "Archive"), Probe.Checked);
        Assert.True(vm.ShowsNasMirror);
        Assert.False(vm.ShowsMirrorRow);
        Assert.Equal(Strings.Settings_GroupFoldersSection_Hint, vm.FolderHint);
    }

    [Fact]
    public async Task TemporaryMode_UnavailableWorkingFolder_HasTheTooltipOfTheNas()
    {
        var group = _ws.CreateGroup("UKÁZKA 1");
        Probe.Set(Path.Combine(group.PcRoot, "Working"), DirectoryState.Unavailable);
        var settings = TempWorkspace.CreateSettings(group);
        settings.WorkingFoldersOnNas = true;

        var vm = Create(settings);
        await vm.Overview.WhenCheckedAsync();

        Assert.Equal(TextFormat.Format(Strings.Settings_NasUnavailable_ToolTip, 5), vm.Overview.PcWorking.StateToolTip);
        vm.WorkingFoldersOnNas = false;
        Assert.Equal(TextFormat.Format(Strings.Settings_PcUnavailable_ToolTip, 5), vm.Overview.PcWorking.StateToolTip);
    }

    [Fact]
    public void TemporaryMode_FieldOfMirrorIsActiveOnlyWithValue()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1"), _ws.CreateGroup("Kancelář", withNas: false)));
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.WorkingFoldersOnNas = true;

        Assert.True(vm.MirrorFieldEnabled);
        vm.SelectedGroup!.NasRoot = "";
        Assert.False(vm.MirrorFieldEnabled);
        Assert.Contains(nameof(SettingsViewModel.MirrorFieldEnabled), changed);
        vm.SelectedGroup = vm.Groups[1];
        Assert.False(vm.MirrorFieldEnabled);
    }

    [Fact]
    public void TemporaryMode_AutomaticSynchronizationCanOnlyBeSwitchedOff()
    {
        var vm = Create(new AppSettings());
        Assert.True(vm.AutoSyncAvailable);

        vm.WorkingFoldersOnNas = true;
        Assert.False(vm.AutoSyncAvailable);

        vm.AutoSyncToNas = true;
        Assert.True(vm.AutoSyncAvailable);
        vm.AutoSyncToNas = false;
        Assert.False(vm.AutoSyncAvailable);
    }

    [Fact]
    public void TemporaryMode_HintShowsTheFolderNamesAsTheyAreSet()
    {
        var settings = new AppSettings { Language = "en", FolderNames = FolderNames.Defaults(AppLanguage.Czech) };
        var vm = Create(settings);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal(TextFormat.Format(Strings.Settings_WorkingFoldersOnNas_Hint, "Aktuální", "Pracovní", "Záloha", "Archiv"), vm.WorkingFoldersOnNasHint);

        vm.FolderNameWorking = " Rozpracované ";
        vm.FolderNameArchive = "";
        Assert.Equal(
            TextFormat.Format(Strings.Settings_WorkingFoldersOnNas_Hint, "Aktuální", "Rozpracované", "Záloha", Strings.Folder_Archive),
            vm.WorkingFoldersOnNasHint);
        Assert.Contains(nameof(SettingsViewModel.WorkingFoldersOnNasHint), changed);
    }

    [Fact]
    public void TemporaryMode_HintFollowsTheLanguageBeforeTheFirstSave()
    {
        var vm = Create(new AppSettings { Language = "en" });

        vm.Languages[2].IsSelected = true;

        var czech = FolderNames.Defaults(AppLanguage.Czech);
        Assert.Equal(TextFormat.Format(Strings.Settings_WorkingFoldersOnNas_Hint, czech.Current, czech.Working, czech.Backup, czech.Archive), vm.WorkingFoldersOnNasHint);
    }

    [Fact]
    public void TemporaryMode_BrowseRootOfWorkingFolders_UsesItsTitle()
    {
        var vm = Create(TempWorkspace.CreateSettings(_ws.CreateGroup("UKÁZKA 1")));
        vm.WorkingFoldersOnNas = true;

        vm.BrowsePcRootCommand.Execute(null);

        Assert.Equal(Strings.Settings_PickWorkingRoot_Title, Assert.Single(Picker.Calls).Title);
    }

    [Fact]
    public void TemporaryMode_SaveWorkingFoldersOnServerOfMainFolder_ShowsError()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", withNas: false);
        group.ServerRoot = @"\\server\Sklep\UKÁZKA 1";
        group.PcRoot = @"\\server\Data\UKÁZKA 1";
        var settings = TempWorkspace.CreateSettings(group);
        settings.WorkingFoldersOnNas = true;
        var vm = Create(settings);

        vm.SaveCommand.Execute(null);

        Assert.Null(vm.Result);
        Assert.Equal(TextFormat.Format(Strings.Settings_Error_WorkingRootOnServer, "UKÁZKA 1", @"\\server\Data\UKÁZKA 1", "server", "UKÁZKA 1"), vm.ErrorText);
    }

    private static string[] Names(SettingsViewModel vm) =>
        [vm.FolderNameServerBackup, vm.FolderNameCurrent, vm.FolderNameWorking, vm.FolderNameBackup, vm.FolderNameArchive];

    private static FolderGroup WithFolders(FolderGroup group, params string[] names)
    {
        group.ManagedFolders = names.Select(name => new ManagedFolder { Name = name }).ToList();
        return group;
    }

    private SettingsViewModel Create(AppSettings settings)
    {
        var vm = new SettingsViewModel(settings, _services.Build(), Path.Combine(_ws.AppData, "settings.json"));
        _created.Add(vm);
        return vm;
    }
}
