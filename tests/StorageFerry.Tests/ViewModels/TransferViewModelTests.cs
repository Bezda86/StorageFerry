// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// The windows Download from company – selection and Upload to company – confirmation (docs/rozbor_m3.md, 2.1, 2.2 and
/// 15; reference: UploadConfirmViewModelTests). Only view models, no disk.
/// </summary>
public sealed class TransferViewModelTests
{
    private static readonly FolderNames Names = FolderNames.Defaults(AppLanguage.English);

    private static CheckItem Item(string fileName)
    {
        var group = new FolderGroup { Name = "UKÁZKA 1", ServerRoot = @"\\server\firma\UKÁZKA 1", PcRoot = @"D:\Úkoly\UKÁZKA 1", Files = [new TrackedFile { FileName = fileName }] };
        return new CheckItem(group, group.Files[0], Names, workingFoldersOnNas: false);
    }

    private static FileCheckResult Check(CheckItem item, FileState state, bool? pcModified = null) =>
        new() { File = item.File, State = state, PcModified = pcModified };

    private static DownloadPlanItem Planned(string name, FileState state, bool selected, string? blocked = null, bool overwrites = false)
    {
        var item = Item(name);
        return new DownloadPlanItem
        {
            Item = item,
            Check = Check(item, state),
            SelectedByDefault = selected,
            Blocked = blocked,
            OverwritesChanges = overwrites,
            Lines = ["Saved on the server on 30/11/2026 14:10."],
            Warning = overwrites ? "overwrites" : null,
        };
    }

    private static UploadCandidate Candidate(string name, string? blocked = null)
    {
        var item = Item(name);
        return new UploadCandidate { Item = item, Check = Check(item, blocked is null ? FileState.ModifiedOnPc : FileState.Locked, true), Blocked = blocked, Lines = ["1. a", "2. b"] };
    }

    // ------------------------------------------------------------------ Download

    [Fact]
    public void Download_ChecksByTheDefaultChoice_AndCountsTheBlocked()
    {
        var window = new DownloadViewModel(
        [
            Planned("A.ods", FileState.ChangedOnServer, selected: true),
            Planned("B.ods", FileState.Ok, selected: false),
            Planned("C.ods", FileState.ServerUnavailable, selected: false, blocked: "Server neodpovídá."),
        ], Names, workingFoldersOnNas: false);

        Assert.Equal(new[] { true, false, false }, window.Items.Select(item => item.IsSelected));
        Assert.Equal(1, window.SelectedCount);
        Assert.Equal(TextFormat.Format(Strings.Download_Summary, 1, 1), window.SummaryText);
        Assert.Equal(TextFormat.Format(Strings.Download_Explanation, "Backup", "Current", "Working"), window.Explanation);
        Assert.Equal(Strings.Status_ChangedOnServer, window.Items[0].StatusText);
        Assert.True(window.Items[2].IsBlocked);
        Assert.Equal("Server neodpovídá.", window.Items[2].Reason);
    }

    [Fact]
    public void Download_BlockedFileCannotBeChecked()
    {
        var window = new DownloadViewModel([Planned("C.ods", FileState.ServerUnavailable, selected: true, blocked: "Server neodpovídá.")], Names, false);

        window.Items[0].IsSelected = true;

        Assert.False(window.Items[0].IsSelected);
        Assert.False(window.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public void Download_Confirm_ReturnsTheCheckedFiles()
    {
        var window = new DownloadViewModel([Planned("A.ods", FileState.ChangedOnServer, true), Planned("B.ods", FileState.Conflict, false, overwrites: true)], Names, false);
        bool? closed = null;
        window.CloseRequested += (_, result) => closed = result;

        window.Items[1].IsSelected = true;
        window.ConfirmCommand.Execute(null);

        Assert.True(closed);
        Assert.Equal(new[] { "A.ods", "B.ods" }, window.Result!.Select(item => item.Item.FileName));
        Assert.True(window.Items[1].HasWarning);
    }

    [Fact]
    public void Download_NothingChecked_CannotBeConfirmed_CancelReturnsNothing()
    {
        var window = new DownloadViewModel([Planned("A.ods", FileState.Ok, false)], Names, false);
        bool? closed = null;
        window.CloseRequested += (_, result) => closed = result;

        Assert.False(window.ConfirmCommand.CanExecute(null));
        window.Items[0].IsSelected = true;
        Assert.True(window.ConfirmCommand.CanExecute(null));

        window.CancelCommand.Execute(null);

        Assert.False(closed);
        Assert.Null(window.Result);
    }

    [Fact]
    public void Download_InTheTemporaryMode_TheBadgeSaysNas()
    {
        var item = Item("A.ods");
        var window = new DownloadViewModel([new DownloadPlanItem { Item = item, Check = Check(item, FileState.PcFileMissing) }], Names, workingFoldersOnNas: true);

        Assert.Equal(Strings.Status_PcFileMissing_OnNas, window.Items[0].StatusText);
    }

    // ------------------------------------------------------------------ Upload (reference)

    [Fact]
    public void Upload_BlockedItemsCannotBeSelectedAndAreNotReturned()
    {
        var ok = Candidate("A.ods");
        var blocked = Candidate("B.ods", "Otevřel Kája Novák.");
        var window = new UploadConfirmViewModel([ok, blocked], Names, false);

        window.Items[1].IsSelected = true;
        bool? closed = null;
        window.CloseRequested += (_, result) => closed = result;
        window.ConfirmCommand.Execute(null);

        Assert.False(window.Items[1].IsSelected);
        Assert.True(closed);
        Assert.Same(ok, Assert.Single(window.Result!));
        Assert.Equal(TextFormat.Format(Strings.Upload_Summary, 1, 1), window.SummaryText);
        Assert.Equal("Otevřel Kája Novák.", window.Items[1].Reason);
    }

    [Fact]
    public void Upload_NothingSelected_ConfirmIsDisabled()
    {
        var window = new UploadConfirmViewModel([Candidate("A.ods")], Names, false);

        window.Items[0].IsSelected = false;

        Assert.False(window.ConfirmCommand.CanExecute(null));
        Assert.Equal(0, window.SelectedCount);
    }

    [Fact]
    public void Upload_Cancel_ReturnsNoResult()
    {
        var window = new UploadConfirmViewModel([Candidate("A.ods")], Names, false);
        bool? closed = null;
        window.CloseRequested += (_, result) => closed = result;

        window.CancelCommand.Execute(null);

        Assert.False(closed);
        Assert.Null(window.Result);
    }

    [Fact]
    public void Upload_ShowsBothWritesAndTheFoldersOfTheSettings()
    {
        var window = new UploadConfirmViewModel([Candidate("A.ods")], Names, false);

        Assert.Equal("1. a" + Environment.NewLine + "2. b", window.Items[0].LinesText);
        Assert.Equal(TextFormat.Format(Strings.Upload_Explanation, "Backup", "Backup", "Current"), window.Explanation);
        Assert.Equal(Strings.Status_ModifiedOnPc, window.Items[0].StatusText);
    }
}
