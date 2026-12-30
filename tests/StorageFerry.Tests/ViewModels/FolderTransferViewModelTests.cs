// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// The managed folders in the window Download from company (docs/rozbor_m3b.md, 6.1 and 16): the checkbox of the folder
/// with three states, the groups and their default choice, the sentences, the new subfolders for the checked files and
/// what the window returns. Only view models, no disk.
/// </summary>
public sealed class FolderTransferViewModelTests
{
    private static readonly FolderNames Names = FolderNames.Defaults(AppLanguage.English);

    private static FolderCheckItem Item(bool onNas = false)
    {
        var group = new FolderGroup { Name = "UKÁZKA 1", ServerRoot = @"\\server\firma\UKÁZKA 1", PcRoot = @"D:\Úkoly\UKÁZKA 1" };
        var folder = new ManagedFolder { Name = "Originals" };
        group.ManagedFolders.Add(folder);
        return new FolderCheckItem(group, folder, Names, onNas);
    }

    private static FolderFileResult Result(string relativePath, FolderFileState state) =>
        new() { RelativePath = relativePath, State = state, Comparison = state };

    private static FolderDownloadFile Planned(string relativePath, FolderDownloadAction action, params string[] newFolders) => new()
    {
        File = Result(relativePath, action switch
        {
            FolderDownloadAction.New => FolderFileState.NewOnServer,
            FolderDownloadAction.Changed => FolderFileState.ChangedOnServer,
            FolderDownloadAction.Return => FolderFileState.DeletedOnPc,
            FolderDownloadAction.Baseline => FolderFileState.Unchanged,
            _ => FolderFileState.Conflict,
        }),
        Action = action,
        SelectedByDefault = action is FolderDownloadAction.New or FolderDownloadAction.Changed,
        Blocked = action == FolderDownloadAction.Blocked ? "changed on both sides" : null,
        IsConflict = action == FolderDownloadAction.Blocked,
        NewFolders = newFolders,
    };

    private static FolderDownloadItem Plan(params FolderDownloadFile[] files) => Plan(ManagedFolderState.ToDownload, false, files);

    private static FolderDownloadItem Plan(ManagedFolderState state, bool onNas, params FolderDownloadFile[] files)
    {
        var item = Item(onNas);
        return new FolderDownloadItem
        {
            Item = item,
            Check = new FolderCheckResult { Folder = item.Folder, State = state, ServerChecked = true, Files = files.Select(file => file.File).ToList() },
            Files = files,
        };
    }

    private static DownloadFolderItemViewModel Folder(FolderDownloadItem plan, bool onNas = false) => new(plan, onNas);

    [Fact]
    public void Folder_NewAndChangedAreChecked_ReturnIsNot_BlockedCannotBe()
    {
        var folder = Folder(Plan(
            Planned("nový.jpg", FolderDownloadAction.New),
            Planned("změněný.jpg", FolderDownloadAction.Changed),
            Planned("smazaný.jpg", FolderDownloadAction.Return),
            Planned("konflikt.jpg", FolderDownloadAction.Blocked)));

        Assert.Equal(
            new[]
            {
                TextFormat.Format(Strings.Download_Folder_GroupNew, 1),
                TextFormat.Format(Strings.Download_Folder_GroupChanged, 1),
                TextFormat.Format(Strings.Download_Folder_GroupReturn, 1),
                TextFormat.Format(Strings.Download_Folder_GroupBlocked, 1),
            },
            folder.Groups.Select(group => group.Header));
        Assert.Equal(new bool?[] { true, true, false, false }, folder.Groups.Select(group => group.IsSelected));
        Assert.True(folder.Groups[3].IsBlocked);
        Assert.Equal("changed on both sides", folder.Groups[3].Files[0].Reason);
        Assert.Equal(2, folder.SelectedCount);
        Assert.Equal(1, folder.BlockedCount);
        Assert.Null(folder.IsSelected);
        Assert.Equal(TextFormat.Format(Strings.Folder_Files, 4), folder.FilesHeader);
        Assert.True(folder.IsExpanded);
        Assert.Equal(Strings.FolderStatus_ToDownload, folder.StatusText);
        Assert.Equal(FileStatusKind.Warning, folder.Kind);
    }

    [Fact]
    public void Folder_Sentences_CopiesAndNoBackup()
    {
        var folder = Folder(Plan(
            Planned("a.jpg", FolderDownloadAction.New),
            Planned("b.jpg", FolderDownloadAction.New),
            Planned("c.jpg", FolderDownloadAction.Changed),
            Planned("d.jpg", FolderDownloadAction.Baseline),
            Planned("e.jpg", FolderDownloadAction.Baseline)));

        Assert.Equal(TextFormat.Format(Strings.Download_Folder_Copies, @"D:\Úkoly\UKÁZKA 1\Originals", 2, 1), folder.CopiesText);
        Assert.Equal(Strings.Download_Folder_NoBackup, folder.NoBackupText);
        Assert.Equal(TextFormat.Format(Strings.Download_Folder_Baselines, 2), folder.BaselinesText);
        Assert.False(folder.IsNothing);
        Assert.Equal(TextFormat.Format(Strings.Folder_Files, 3), folder.FilesHeader);
    }

    [Fact]
    public void Folder_OnlyNewFiles_HasNoWarningWithoutBackup()
    {
        var folder = Folder(Plan(Planned("a.jpg", FolderDownloadAction.New)));

        Assert.False(folder.HasNoBackup);
        Assert.False(folder.HasBaselines);
    }

    [Fact]
    public void Folder_NewSubfolders_FollowTheCheckedFiles()
    {
        var folder = Folder(Plan(
            Planned(@"Sklep 2027\Román\a.jpg", FolderDownloadAction.New, "Sklep 2027", @"Sklep 2027\Román"),
            Planned(@"Sklep 2027\b.jpg", FolderDownloadAction.New, "Sklep 2027"),
            Planned(@"Archiv\c.jpg", FolderDownloadAction.Return, "Archiv")));

        Assert.Equal(TextFormat.Format(Strings.Download_Folder_NewSubfolders, @"Sklep 2027, Sklep 2027\Román"), folder.NewSubfoldersText);

        folder.Groups[0].Files[0].IsSelected = false;
        Assert.Equal(TextFormat.Format(Strings.Download_Folder_NewSubfolders, "Sklep 2027"), folder.NewSubfoldersText);

        folder.Groups[0].Files[1].IsSelected = false;
        Assert.False(folder.HasNewSubfolders);

        folder.Groups[1].Files[0].IsSelected = true;
        Assert.Equal(TextFormat.Format(Strings.Download_Folder_NewSubfolders, "Archiv"), folder.NewSubfoldersText);
    }

    [Fact]
    public void Folder_TheCheckboxOfTheFolder_HasThreeStates()
    {
        var folder = Folder(Plan(
            Planned("a.jpg", FolderDownloadAction.New),
            Planned("b.jpg", FolderDownloadAction.Return),
            Planned("c.jpg", FolderDownloadAction.Blocked)));
        var changes = 0;
        folder.SelectionChanged += (_, _) => changes++;

        Assert.Null(folder.IsSelected);

        // A click on a part (WPF reports false) checks all that can be chosen – never what is blocked.
        folder.IsSelected = false;
        Assert.True(folder.IsSelected);
        Assert.Equal(2, folder.SelectedCount);
        Assert.False(folder.Groups[2].Files[0].IsSelected);

        folder.IsSelected = false;
        Assert.False(folder.IsSelected);
        Assert.Equal(0, folder.SelectedCount);
        Assert.False(folder.HasChoice);
        Assert.True(changes > 0);
    }

    [Fact]
    public void Group_AClickOnAPart_ChecksAll_TheNextOneUnchecksAll()
    {
        var folder = Folder(Plan(Planned("a.jpg", FolderDownloadAction.New), Planned("b.jpg", FolderDownloadAction.New)));
        var group = folder.Groups[0];
        group.Files[0].IsSelected = false;
        Assert.Null(group.IsSelected);

        group.IsSelected = false;
        Assert.True(group.IsSelected);

        group.IsSelected = false;
        Assert.False(group.IsSelected);
        Assert.All(group.Files, file => Assert.False(file.IsSelected));
    }

    [Fact]
    public void Folder_BlockedFileCannotBeChecked()
    {
        var folder = Folder(Plan(Planned("a.jpg", FolderDownloadAction.Blocked)));

        folder.Groups[0].Files[0].IsSelected = true;
        folder.Groups[0].IsSelected = true;

        Assert.False(folder.Groups[0].Files[0].IsSelected);
        Assert.False(folder.Groups[0].CanSelect);
        Assert.False(folder.CanDownload);
        Assert.Null(folder.Choice());
    }

    [Fact]
    public void Folder_WithOnlyBaselines_IsCheckedAndTakesPart_UntilUnchecked()
    {
        var folder = Folder(Plan(Planned("a.jpg", FolderDownloadAction.Baseline), Planned("b.jpg", FolderDownloadAction.Baseline)));

        Assert.True(folder.CanDownload);
        Assert.True(folder.IsSelected);
        Assert.False(folder.HasFiles);
        Assert.True(folder.HasChoice);
        Assert.Equal(new[] { "a.jpg", "b.jpg" }, folder.Choice()!.Files.Select(file => file.RelativePath));

        folder.IsSelected = false;

        Assert.False(folder.IsSelected);
        Assert.False(folder.HasChoice);
        Assert.Null(folder.Choice());
    }

    [Fact]
    public void Folder_Choice_HasTheCheckedFilesAndTheBaselines()
    {
        var folder = Folder(Plan(
            Planned("a.jpg", FolderDownloadAction.New),
            Planned("b.jpg", FolderDownloadAction.Changed),
            Planned("c.jpg", FolderDownloadAction.Return),
            Planned("d.jpg", FolderDownloadAction.Baseline),
            Planned("e.jpg", FolderDownloadAction.Blocked)));

        folder.Groups[1].Files[0].IsSelected = false;
        folder.Groups[2].Files[0].IsSelected = true;

        Assert.Equal(new[] { "a.jpg", "c.jpg", "d.jpg" }, folder.Choice()!.Files.Select(file => file.RelativePath));
    }

    [Fact]
    public void Folder_NothingNew_IsGreyWithASentence()
    {
        var folder = Folder(Plan(ManagedFolderState.Unchanged, false));

        Assert.True(folder.IsNothing);
        Assert.False(folder.CanDownload);
        Assert.False(folder.IsBlocked);
        Assert.False(folder.IsSelected);
        Assert.False(folder.HasFiles);
    }

    [Fact]
    public void Folder_ThatCannotBeDownloaded_ShowsTheReasonAndCountsAsOne()
    {
        var item = Item();
        var plan = new FolderDownloadItem
        {
            Item = item,
            Check = new FolderCheckResult { Folder = item.Folder, State = ManagedFolderState.ServerFolderMissing, Detail = "missing on the server" },
            Blocked = "missing on the server",
        };

        var folder = Folder(plan);

        Assert.True(folder.IsBlocked);
        Assert.Equal("missing on the server", folder.Reason);
        Assert.Equal(1, folder.BlockedCount);
        Assert.False(folder.IsNothing);
        folder.IsSelected = true;
        Assert.False(folder.IsSelected);
    }

    [Fact]
    public void Folder_ALongList_StartsClosed()
    {
        var files = Enumerable.Range(0, 11).Select(index => Planned($"foto {index:00}.jpg", FolderDownloadAction.New)).ToArray();

        var folder = Folder(Plan(files));

        Assert.False(folder.IsExpanded);
        Assert.Equal(TextFormat.Format(Strings.Folder_Files, 11), folder.FilesHeader);
    }

    [Fact]
    public void Folder_InTheTemporaryMode_TheTextsSayNas()
    {
        var folder = Folder(Plan(ManagedFolderState.ToDownload, true, Planned(@"Nová\a.jpg", FolderDownloadAction.Changed, "Nová"), Planned("b.jpg", FolderDownloadAction.Return)), onNas: true);

        Assert.Equal(Strings.Download_Folder_NoBackup_OnNas, folder.NoBackupText);
        Assert.Equal(TextFormat.Format(Strings.Download_Folder_NewSubfolders_OnNas, "Nová"), folder.NewSubfoldersText);
        Assert.Equal(TextFormat.Format(Strings.Download_Folder_GroupReturn_OnNas, 1), folder.Groups[1].Header);
    }

    // ------------------------------------------------------------------ The window

    [Fact]
    public void Window_CountsTheFilesOfTheFolders_AndReturnsTheFolders()
    {
        var window = new DownloadViewModel([], [Plan(Planned("a.jpg", FolderDownloadAction.New), Planned("b.jpg", FolderDownloadAction.Blocked))], Names, false);
        bool? closed = null;
        window.CloseRequested += (_, result) => closed = result;

        Assert.True(window.HasFolders);
        Assert.Equal(Strings.Download_FoldersExplanation, window.FoldersExplanation);
        Assert.Equal(1, window.SelectedCount);
        Assert.Equal(TextFormat.Format(Strings.Download_Summary, 1, 1), window.SummaryText);
        Assert.True(window.ConfirmCommand.CanExecute(null));

        window.ConfirmCommand.Execute(null);

        Assert.True(closed);
        Assert.Empty(window.Result!);
        var choice = Assert.Single(window.FolderResult);
        Assert.Equal(new[] { "a.jpg" }, choice.Files.Select(file => file.RelativePath));
    }

    [Fact]
    public void Window_UncheckingTheFolder_DisablesTheDownload()
    {
        var window = new DownloadViewModel([], [Plan(Planned("a.jpg", FolderDownloadAction.New))], Names, false);
        var changes = new List<string?>();
        window.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        window.Folders[0].IsSelected = false;

        Assert.False(window.ConfirmCommand.CanExecute(null));
        Assert.Equal(0, window.SelectedCount);
        Assert.Contains(nameof(DownloadViewModel.SummaryText), changes);
    }

    [Fact]
    public void Window_OnlyBaselines_CanBeConfirmed()
    {
        var window = new DownloadViewModel([], [Plan(Planned("a.jpg", FolderDownloadAction.Baseline))], Names, false);

        Assert.Equal(0, window.SelectedCount);
        Assert.True(window.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public void Window_WithoutFolders_HasNoSentenceAboutThem()
    {
        var window = new DownloadViewModel([], Names, false);

        Assert.False(window.HasFolders);
        Assert.Empty(window.FolderResult);
    }

    [Fact]
    public void Window_InTheTemporaryMode_TheSentenceSaysNas()
    {
        var window = new DownloadViewModel([], [Plan(ManagedFolderState.ToDownload, true, Planned("a.jpg", FolderDownloadAction.New))], Names, workingFoldersOnNas: true);

        Assert.Equal(Strings.Download_FoldersExplanation_OnNas, window.FoldersExplanation);
    }
}
