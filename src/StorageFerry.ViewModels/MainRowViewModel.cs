// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// Row of the list in the main window: a managed file (<see cref="FileRowViewModel"/>) or a managed folder
/// (<see cref="ManagedFolderRowViewModel"/>, docs/rozbor_m3b.md, 5.2). The columns and the tooltip of the row are the
/// same for both; the check fills in the status, the details and the last download or upload. Nothing here touches the
/// disk or the network.
/// </summary>
public abstract class MainRowViewModel : ViewModelBase
{
    /// <summary>Shown instead of a path or a version that is not there; a symbol, the same in every language.</summary>
    protected const string NoPath = "–";

    /// <summary>Arrows of the column Last sync: downloaded from the company, uploaded to it; the word is in the tooltip.</summary>
    private const string DownloadedArrow = "↓";
    private const string UploadedArrow = "↑";

    private string _statusText = Strings.Status_NotChecked;
    private FileStatusKind _kind = FileStatusKind.Neutral;
    private string _detail = string.Empty;
    private string _detailToolTip = string.Empty;
    private string _versionText = NoPath;
    private string _lastSyncText = NoPath;
    private string _lastSyncToolTip = string.Empty;

    /// <param name="foldersHeader">First line of the tooltip of the row.</param>
    /// <param name="folders">Lines of the tooltip: place, folder, full path.</param>
    /// <param name="hasNas">The group has a root folder on the NAS.</param>
    /// <param name="workingFoldersOnNas">Temporary mode: the working folders (place PC) are on the NAS and the NAS as a mirror is not used.</param>
    protected MainRowViewModel(FolderGroup group, string foldersHeader, IReadOnlyList<FolderLineViewModel> folders, bool hasNas, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(folders);

        Group = group;
        GroupName = AppSettings.NameOf(group);
        FoldersHeader = foldersHeader;
        Folders = folders;
        HasNas = hasNas;
        WorkingFoldersOnNas = workingFoldersOnNas;
    }

    public FolderGroup Group { get; }

    /// <summary>Id of the file or of the managed folder in the settings.</summary>
    public abstract Guid Id { get; }

    /// <summary>Name in the column File: the display name of the file, or the name of the managed folder.</summary>
    public abstract string Name { get; }

    /// <summary>The row is a managed folder: the column File shows the icon of a folder.</summary>
    public virtual bool IsFolder => false;

    /// <summary>Name of the folder group (column Group).</summary>
    public string GroupName { get; }

    /// <summary>First line of the tooltip: "Seznam nářadí.ods in the group UKÁZKA 1".</summary>
    public string FoldersHeader { get; }

    /// <summary>Folders of the row in the tooltip: place, folder, full path.</summary>
    public IReadOnlyList<FolderLineViewModel> Folders { get; }

    /// <summary>The group has a root folder on the NAS; otherwise the tooltip says so instead of the folders on the NAS.</summary>
    public bool HasNas { get; }

    /// <summary>Temporary mode: the working folders are on the NAS (docs/rozbor_m1c.md, 5).</summary>
    public bool WorkingFoldersOnNas { get; }

    /// <summary>The tooltip says that the group has no root folder on the NAS – not in the temporary mode, which does not use it.</summary>
    public bool ShowsNasNotSet => !HasNas && !WorkingFoldersOnNas;

    public string NasNotSetText => Strings.Main_FileFolders_NasNotSet;

    /// <summary>Text of the colored badge (column Status); with "NAS" instead of "PC" in the temporary mode.</summary>
    public string StatusText
    {
        get => _statusText;
        protected set => SetProperty(ref _statusText, value);
    }

    /// <summary>Color of the badge (design/vzhled.md).</summary>
    public FileStatusKind Kind
    {
        get => _kind;
        protected set => SetProperty(ref _kind, value);
    }

    /// <summary>Sentences of the column Details; on one line in the window.</summary>
    public string Detail
    {
        get => _detail;
        protected set => SetProperty(ref _detail, value);
    }

    /// <summary>Tooltip of the column Details: the whole text, for a managed folder with all numbers (docs/rozbor_m3b.md, 5.2).</summary>
    public string DetailToolTip
    {
        get => _detailToolTip;
        protected set => SetProperty(ref _detailToolTip, value);
    }

    /// <summary>Subject of the working copy / of the file on the server: "2.3 / 2.4", "–" without a Subject or for a folder, "?" not read.</summary>
    public string VersionText
    {
        get => _versionText;
        protected set => SetProperty(ref _versionText, value);
    }

    /// <summary>The newer of the last download and upload with its arrow: "↓ 29.11.2026 14:10"; "–" without any.</summary>
    public string LastSyncText
    {
        get => _lastSyncText;
        private set => SetProperty(ref _lastSyncText, value);
    }

    /// <summary>The words for the arrows: "Downloaded 29.11.2026 14:10", on another line the upload; empty without any.</summary>
    public string LastSyncToolTip
    {
        get => _lastSyncToolTip;
        private set => SetProperty(ref _lastSyncToolTip, value);
    }

    /// <summary>The column Last sync from the times of the last download and upload.</summary>
    protected void ShowLastSync(DateTime? download, DateTime? upload)
    {
        if (download is null && upload is null)
        {
            LastSyncText = NoPath;
            LastSyncToolTip = string.Empty;
            return;
        }

        LastSyncText = upload is not null && (download is null || upload > download)
            ? $"{UploadedArrow} {Local(upload.Value)}"
            : $"{DownloadedArrow} {Local(download!.Value)}";

        var lines = new List<string>();
        if (download is not null)
            lines.Add(TextFormat.Format(Strings.Main_LastSync_Downloaded, Local(download.Value)));
        if (upload is not null)
            lines.Add(TextFormat.Format(Strings.Main_LastSync_Uploaded, Local(upload.Value)));
        LastSyncToolTip = string.Join(Environment.NewLine, lines);
    }

    /// <summary>A time in UTC as the local date and time in the format of the language ("g").</summary>
    protected static string Local(DateTime utc) => utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}
