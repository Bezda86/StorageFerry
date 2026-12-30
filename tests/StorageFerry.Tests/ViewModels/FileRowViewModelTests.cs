// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Localization;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>A row of the list of files: the status by the place of the working folders, the versions and Last sync.</summary>
public sealed class FileRowViewModelTests
{
    private static readonly FolderGroup Group = new() { Name = "UKÁZKA 1", ServerRoot = @"\\server\Sklep\UKÁZKA 1", PcRoot = @"D:\Úkoly\UKÁZKA 1" };
    private static readonly TrackedFile File = new() { FileName = "Seznam.ods" };

    private static FileRowViewModel Row(bool onNas = false, FileSyncState? state = null) =>
        new(Group, File, FolderNames.Defaults(AppLanguage.English), onNas, state);

    public static TheoryData<FileState, bool?, string, string> Statuses => new()
    {
        { FileState.NotChecked, false, Strings.Status_NotChecked, Strings.Status_NotChecked },
        { FileState.NotChecked, true, Strings.Status_ModifiedNotChecked, Strings.Status_ModifiedNotChecked_OnNas },
        { FileState.NotDownloaded, null, Strings.Status_NotDownloaded, Strings.Status_NotDownloaded },
        { FileState.Ok, false, Strings.Status_Ok, Strings.Status_Ok },
        { FileState.ModifiedOnPc, true, Strings.Status_ModifiedOnPc, Strings.Status_ModifiedOnPc },
        { FileState.NewOnPc, null, Strings.Status_NewOnPc, Strings.Status_NewOnPc_OnNas },
        { FileState.ChangedOnServer, false, Strings.Status_ChangedOnServer, Strings.Status_ChangedOnServer },
        { FileState.ServerFileMissing, null, Strings.Status_ServerFileMissing, Strings.Status_ServerFileMissing },
        { FileState.PcFileMissing, null, Strings.Status_PcFileMissing, Strings.Status_PcFileMissing_OnNas },
        { FileState.Conflict, true, Strings.Status_Conflict, Strings.Status_Conflict },
        { FileState.Locked, null, Strings.Status_Locked, Strings.Status_Locked },
        { FileState.ServerUnavailable, null, Strings.Status_ServerUnavailable, Strings.Status_ServerUnavailable },
        { FileState.WorkingFoldersUnavailable, null, Strings.Status_WorkingFoldersUnavailable_Disk, Strings.Status_WorkingFoldersUnavailable_Nas },
        { FileState.Error, null, Strings.Status_Error, Strings.Status_Error },
    };

    [Theory]
    [MemberData(nameof(Statuses))]
    public void StatusText_FollowsThePlaceOfTheWorkingFolders(FileState state, bool? modified, string onPc, string onNas)
    {
        Assert.Equal(onPc, FileRowViewModel.StatusTextOf(state, modified, workingFoldersOnNas: false));
        Assert.Equal(onNas, FileRowViewModel.StatusTextOf(state, modified, workingFoldersOnNas: true));
    }

    [Fact]
    public void BeforeTheCheck_IsNotChecked()
    {
        var row = Row();

        Assert.Equal(Strings.Status_NotChecked, row.StatusText);
        Assert.Equal(FileStatusKind.Neutral, row.Kind);
        Assert.Empty(row.Detail);
        Assert.Equal("–", row.LastSyncText);
        Assert.Empty(row.LastSyncToolTip);
    }

    [Fact]
    public void Apply_ShowsStatusColorDetailAndVersions()
    {
        var row = Row(onNas: true);

        row.Apply(new FileCheckResult
        {
            File = File,
            State = FileState.ModifiedOnPc,
            Detail = "Pracovní kopie je upravená.",
            PcModified = true,
            WorkingChecked = true,
            ServerChecked = true,
            PcVersion = "2.3",
            ServerVersion = "2.4",
        }, null);

        Assert.Equal(Strings.Status_ModifiedOnPc, row.StatusText);
        Assert.Equal(FileStatusKind.Info, row.Kind);
        Assert.Equal("Pracovní kopie je upravená.", row.Detail);
        Assert.Equal("2.3 / 2.4", row.VersionText);
    }

    [Theory]
    [InlineData(true, null, true, null, "– / –")]
    [InlineData(true, "2.3", false, null, "2.3 / ?")]
    [InlineData(false, null, true, "2.4", "? / 2.4")]
    public void Versions_DashWithoutSubjectQuestionMarkNotRead(bool workingChecked, string? pc, bool serverChecked, string? server, string expected)
    {
        var row = Row();

        row.Apply(new FileCheckResult { File = File, State = FileState.NotDownloaded, WorkingChecked = workingChecked, PcVersion = pc, ServerChecked = serverChecked, ServerVersion = server }, null);

        Assert.Equal(expected, row.VersionText);
    }

    [Fact]
    public void LastSync_DownloadWithArrowAndWordInTheToolTip()
    {
        var downloaded = new DateTime(2026, 11, 29, 13, 10, 0, DateTimeKind.Utc);

        var row = Row(state: new FileSyncState { LastDownloadUtc = downloaded });

        var local = downloaded.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        Assert.Equal("↓ " + local, row.LastSyncText);
        Assert.Equal(TextFormat.Format(Strings.Main_LastSync_Downloaded, local), row.LastSyncToolTip);
    }

    [Fact]
    public void LastSync_NewerUploadWinsAndTheToolTipHasBoth()
    {
        var downloaded = new DateTime(2026, 11, 29, 13, 10, 0, DateTimeKind.Utc);
        var uploaded = downloaded.AddHours(3);

        var row = Row(state: new FileSyncState { LastDownloadUtc = downloaded, LastUploadUtc = uploaded });

        string Local(DateTime utc) => utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        Assert.Equal("↑ " + Local(uploaded), row.LastSyncText);
        Assert.Equal(
            TextFormat.Format(Strings.Main_LastSync_Downloaded, Local(downloaded)) + Environment.NewLine + TextFormat.Format(Strings.Main_LastSync_Uploaded, Local(uploaded)),
            row.LastSyncToolTip);
    }
}
