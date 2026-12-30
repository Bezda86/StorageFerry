// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// The managed folders in the window Upload to company – confirmation (docs/rozbor_m3b.md, 7.1 and 16): every write to the
/// server is shown (CLAUDE.md, rule 1) – the new files, the new subfolders with their full paths for the checked files,
/// the files overwritten without a backup with the warning, the files to return and the files that cannot be uploaded;
/// the default choice, the checkbox with three states, the counts and what the window returns. Only view models, no disk.
/// </summary>
public sealed class FolderUploadViewModelTests
{
    private const string ServerFolder = @"\\server\firma\UKÁZKA 1\Nabídky";

    private static readonly FolderNames Names = FolderNames.Defaults(AppLanguage.English);

    private static FolderCheckItem Item(bool onNas = false)
    {
        var group = new FolderGroup { Name = "UKÁZKA 1", ServerRoot = @"\\server\firma\UKÁZKA 1", PcRoot = @"D:\Úkoly\UKÁZKA 1" };
        var folder = new ManagedFolder { Name = "Nabídky" };
        group.ManagedFolders.Add(folder);
        return new FolderCheckItem(group, folder, Names, onNas);
    }

    private static FolderUploadFile Planned(string relativePath, FolderUploadAction action, params string[] newFolders) => new()
    {
        File = new FolderFileResult
        {
            RelativePath = relativePath,
            State = action switch
            {
                FolderUploadAction.New => FolderFileState.NewOnPc,
                FolderUploadAction.Changed => FolderFileState.ChangedOnPc,
                FolderUploadAction.Return => FolderFileState.DeletedOnServer,
                FolderUploadAction.Baseline => FolderFileState.Unchanged,
                _ => FolderFileState.Conflict,
            },
            Comparison = FolderFileState.Unchanged,
        },
        Action = action,
        SelectedByDefault = action is FolderUploadAction.New or FolderUploadAction.Changed,
        Target = Path.Combine(ServerFolder, relativePath),
        Note = action == FolderUploadAction.Changed ? "saved on the PC on 8/12/2026 10:15" : null,
        Blocked = action == FolderUploadAction.Blocked ? "changed on both sides" : null,
        IsConflict = action == FolderUploadAction.Blocked,
        NewFolders = newFolders,
    };

    private static FolderUploadItem Plan(params FolderUploadFile[] files)
    {
        var item = Item();
        return new FolderUploadItem
        {
            Item = item,
            Check = new FolderCheckResult { Folder = item.Folder, State = ManagedFolderState.DownloadAndUpload, ServerChecked = true, Files = files.Select(file => file.File).ToList() },
            Files = files,
        };
    }

    private static UploadFolderItemViewModel Folder(params FolderUploadFile[] files) => new(Plan(files), workingFoldersOnNas: false);

    [Fact]
    public void Folder_ShowsEveryWrite_NewAndChangedAreChecked_ReturnIsNot_BlockedCannotBe()
    {
        var folder = Folder(
            Planned(@"Rýmy\Nová\Nabídka R-12.pdf", FolderUploadAction.New, "Rýmy", @"Rýmy\Nová"),
            Planned(@"Pohádky\Nabídka 2026-033.pdf", FolderUploadAction.Changed),
            Planned("smazaný.pdf", FolderUploadAction.Return),
            Planned("Souhrn nabídek.ods", FolderUploadAction.Blocked));

        var newGroup = Assert.Single(folder.NewGroups);
        Assert.Equal(TextFormat.Format(Strings.Upload_Folder_New, 1), newGroup.Header);
        Assert.Equal(
            new[]
            {
                TextFormat.Format(Strings.Upload_Folder_Overwritten, 1),
                TextFormat.Format(Strings.Upload_Folder_Return, 1),
                TextFormat.Format(Strings.Upload_Folder_Blocked, 1),
            },
            folder.LaterGroups.Select(group => group.Header));
        Assert.Equal(new bool?[] { true, true, false, false }, folder.NewGroups.Concat(folder.LaterGroups).Select(group => group.IsSelected));
        Assert.Equal(Strings.Upload_Folder_NoBackupWarning, folder.LaterGroups[0].Warning);
        Assert.All(folder.LaterGroups.Skip(1).Append(newGroup), group => Assert.False(group.HasWarning));
        Assert.Equal("saved on the PC on 8/12/2026 10:15", folder.LaterGroups[0].Files[0].Note);
        Assert.Equal(Path.Combine(ServerFolder, @"Pohádky\Nabídka 2026-033.pdf"), folder.LaterGroups[0].Files[0].ToolTip);
        Assert.True(folder.LaterGroups[2].IsBlocked);
        Assert.Equal("changed on both sides", folder.LaterGroups[2].Files[0].Reason);
        Assert.Equal(2, folder.SelectedCount);
        Assert.Equal(1, folder.BlockedCount);
        Assert.Null(folder.IsSelected);
        Assert.True(folder.CanUpload);
        Assert.Equal(Strings.FolderStatus_DownloadAndUpload, folder.StatusText);
    }

    [Fact]
    public void Folder_NewSubfolders_FollowTheCheckedFiles_WithTheirFullPaths()
    {
        var folder = Folder(
            Planned(@"Rýmy\Nová\Nabídka R-12.pdf", FolderUploadAction.New, "Rýmy", @"Rýmy\Nová"),
            Planned(@"Rýmy\Další.pdf", FolderUploadAction.New, "Rýmy"),
            Planned(@"Archiv\smazaný.pdf", FolderUploadAction.Return, "Archiv"));
        var changes = new List<string?>();
        folder.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        Assert.Equal(new[] { Path.Combine(ServerFolder, "Rýmy"), Path.Combine(ServerFolder, @"Rýmy\Nová") }, folder.NewSubfolders);
        Assert.Equal(TextFormat.Format(Strings.Upload_Folder_NewSubfolders, 2), folder.NewSubfoldersHeader);

        folder.NewGroups[0].Files[0].IsSelected = false;
        Assert.Equal(new[] { Path.Combine(ServerFolder, "Rýmy") }, folder.NewSubfolders);
        Assert.Contains(nameof(UploadFolderItemViewModel.NewSubfolders), changes);
        Assert.Contains(nameof(UploadFolderItemViewModel.NewSubfoldersHeader), changes);

        folder.NewGroups[0].Files[1].IsSelected = false;
        folder.LaterGroups[0].Files[0].IsSelected = true;
        Assert.Equal(new[] { Path.Combine(ServerFolder, "Archiv") }, folder.NewSubfolders);

        folder.LaterGroups[0].Files[0].IsSelected = false;
        Assert.False(folder.HasNewSubfolders);
        Assert.False(folder.IsSelected);
    }

    [Fact]
    public void Folder_OnlyNewFiles_HasNoWarningWithoutBackup()
    {
        var folder = Folder(Planned("nový.pdf", FolderUploadAction.New));

        Assert.Empty(folder.LaterGroups);
        Assert.DoesNotContain(folder.NewGroups, group => group.HasWarning);
        Assert.False(folder.HasNewSubfolders);
        Assert.True(folder.IsSelected);
    }

    [Fact]
    public void Folder_TheCheckboxOfTheFolder_HasThreeStates()
    {
        var folder = Folder(Planned("a.pdf", FolderUploadAction.New), Planned("b.pdf", FolderUploadAction.Changed));

        Assert.True(folder.IsSelected);
        folder.NewGroups[0].Files[0].IsSelected = false;
        Assert.Null(folder.IsSelected);

        // A click on a part checks all (as in Windows), the next one unchecks all.
        folder.IsSelected = false;
        Assert.True(folder.IsSelected);
        folder.IsSelected = false;
        Assert.False(folder.IsSelected);
        Assert.Equal(0, folder.SelectedCount);
    }

    [Fact]
    public void Folder_Choice_HasTheCheckedFilesAndTheBaselines_OnlyWhenAFileIsChecked()
    {
        var folder = Folder(
            Planned("nový.pdf", FolderUploadAction.New),
            Planned("smazaný.pdf", FolderUploadAction.Return),
            Planned("stejný.pdf", FolderUploadAction.Baseline),
            Planned("konflikt.pdf", FolderUploadAction.Blocked));

        var choice = folder.Choice();
        Assert.NotNull(choice);
        Assert.Equal(new[] { "nový.pdf", "stejný.pdf" }, choice.Files.Select(file => file.RelativePath));
        Assert.Equal(TextFormat.Format(Strings.Upload_Folder_Baselines, 1), folder.BaselinesText);

        // Without a checked file the folder is not checked and its baselines wait for the next operation (4.5).
        folder.NewGroups[0].Files[0].IsSelected = false;
        Assert.False(folder.IsSelected);
        Assert.False(folder.HasChoice);
        Assert.Null(folder.Choice());
    }

    [Fact]
    public void Folder_WithOnlyBlockedFiles_IsGrey_AndCannotBeChecked()
    {
        var folder = Folder(Planned("konflikt.pdf", FolderUploadAction.Blocked));

        Assert.False(folder.CanUpload);
        Assert.False(folder.IsSelected);
        folder.IsSelected = true;
        Assert.False(folder.IsSelected);
        Assert.Equal(1, folder.BlockedCount);
        Assert.Null(folder.Choice());
    }

    [Fact]
    public void Folder_ThatCannotBeUploaded_ShowsTheReasonAndCountsAsOne()
    {
        var item = Item();
        var plan = new FolderUploadItem
        {
            Item = item,
            Check = new FolderCheckResult { Folder = item.Folder, State = ManagedFolderState.ServerFolderMissing },
            Blocked = Strings.Upload_Folder_Missing,
        };

        var folder = new UploadFolderItemViewModel(plan, workingFoldersOnNas: false);

        Assert.True(folder.IsBlocked);
        Assert.False(folder.CanUpload);
        Assert.Equal(Strings.Upload_Folder_Missing, folder.Reason);
        Assert.Equal(1, folder.BlockedCount);
        Assert.Empty(folder.NewGroups);
        Assert.Empty(folder.LaterGroups);
    }

    [Fact]
    public void Window_CountsTheFilesOfTheFolders_AndReturnsTheFolders()
    {
        var window = new UploadConfirmViewModel([], [Plan(Planned("a.pdf", FolderUploadAction.New), Planned("b.pdf", FolderUploadAction.Blocked))], Names, false);
        bool? closed = null;
        window.CloseRequested += (_, result) => closed = result;

        Assert.True(window.HasFolders);
        Assert.False(window.HasItems);
        Assert.Equal(Strings.Upload_FoldersExplanation, window.FoldersExplanation);
        Assert.Equal(1, window.SelectedCount);
        Assert.Equal(TextFormat.Format(Strings.Upload_Summary, 1, 1), window.SummaryText);
        Assert.True(window.ConfirmCommand.CanExecute(null));

        window.ConfirmCommand.Execute(null);

        Assert.True(closed);
        Assert.Empty(window.Result!);
        var choice = Assert.Single(window.FolderResult);
        Assert.Equal(new[] { "a.pdf" }, choice.Files.Select(file => file.RelativePath));
    }

    [Fact]
    public void Window_UncheckingTheFolder_DisablesTheUpload()
    {
        var window = new UploadConfirmViewModel([], [Plan(Planned("a.pdf", FolderUploadAction.New), Planned("b.pdf", FolderUploadAction.Baseline))], Names, false);
        var changes = new List<string?>();
        window.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        window.Folders[0].IsSelected = false;

        Assert.False(window.ConfirmCommand.CanExecute(null));
        Assert.Equal(0, window.SelectedCount);
        Assert.Contains(nameof(UploadConfirmViewModel.SummaryText), changes);
    }

    [Fact]
    public void Window_WithoutFolders_IsAsInM3()
    {
        var window = new UploadConfirmViewModel([], Names, false);

        Assert.False(window.HasFolders);
        Assert.Empty(window.Folders);
        Assert.Empty(window.FolderResult);
        Assert.False(window.ConfirmCommand.CanExecute(null));
    }
}
