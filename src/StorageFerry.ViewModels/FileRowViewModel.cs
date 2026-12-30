// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// Row of a managed file in the main window: the name, the group and in the tooltip all folders of the file with their
/// full paths; the check fills in the status, the details, the versions and the last download or upload
/// (docs/rozbor_m2.md, 3). Nothing here touches the disk or the network.
/// </summary>
public sealed class FileRowViewModel : MainRowViewModel
{
    /// <summary>The folders shown in the tooltip: on the server the main folder and Backup, on the PC and the NAS the four subfolders.</summary>
    private static readonly FolderKind[] ShownKinds =
        [FolderKind.ServerMain, FolderKind.ServerBackup, FolderKind.Current, FolderKind.Working, FolderKind.Backup, FolderKind.Archive];

    /// <summary>A version that could not be found out (the server or the working folders were not read).</summary>
    private const string Unknown = "?";

    /// <param name="workingFoldersOnNas">Temporary mode: the working folders (place PC) are on the NAS and the NAS as a mirror is not used.</param>
    /// <param name="state">State of the file for the column Last sync, or null.</param>
    public FileRowViewModel(FolderGroup group, TrackedFile file, FolderNames names, bool workingFoldersOnNas = false, FileSyncState? state = null)
        : this(group, file, GroupFolders.For(group, names ?? throw new ArgumentNullException(nameof(names))), workingFoldersOnNas, state)
    {
    }

    private FileRowViewModel(FolderGroup group, TrackedFile file, GroupFolders folders, bool workingFoldersOnNas, FileSyncState? state)
        : base(
            group,
            TextFormat.Format(Strings.Main_FileFolders_Header, (file ?? throw new ArgumentNullException(nameof(file))).FileName.Trim(), AppSettings.NameOf(group)),
            Lines(folders, withMirror: folders.HasNas && !workingFoldersOnNas, workingFoldersOnNas),
            folders.HasNas,
            workingFoldersOnNas)
    {
        File = file;
        ShowLastSync(state?.LastDownloadUtc, state?.LastUploadUtc);
    }

    public TrackedFile File { get; }

    public override Guid Id => File.Id;

    public override string Name => File.EffectiveName;

    /// <summary>Shows the result of the check and the state of the file.</summary>
    public void Apply(FileCheckResult result, FileSyncState? state)
    {
        ArgumentNullException.ThrowIfNull(result);

        StatusText = StatusTextOf(result.State, result.PcModified, WorkingFoldersOnNas);
        Kind = result.Kind;
        Detail = string.Join(" ", new[] { result.Detail, result.LinkDetail }.Where(part => part.Length > 0));
        DetailToolTip = Detail;

        var working = result.WorkingChecked ? result.PcVersion ?? NoPath : Unknown;
        var server = result.ServerChecked ? result.ServerVersion ?? NoPath : Unknown;
        VersionText = $"{working} / {server}";

        ShowLastSync(state?.LastDownloadUtc, state?.LastUploadUtc);
    }

    /// <summary>Text of a status in the language of the application; the statuses with "PC" say "NAS" in the temporary mode.</summary>
    public static string StatusTextOf(FileState state, bool? pcModified, bool workingFoldersOnNas) => state switch
    {
        FileState.NotChecked when pcModified == true => workingFoldersOnNas ? Strings.Status_ModifiedNotChecked_OnNas : Strings.Status_ModifiedNotChecked,
        FileState.NotChecked => Strings.Status_NotChecked,
        FileState.NotDownloaded => Strings.Status_NotDownloaded,
        FileState.Ok => Strings.Status_Ok,
        FileState.ModifiedOnPc => Strings.Status_ModifiedOnPc,
        FileState.NewOnPc => workingFoldersOnNas ? Strings.Status_NewOnPc_OnNas : Strings.Status_NewOnPc,
        FileState.ChangedOnServer => Strings.Status_ChangedOnServer,
        FileState.ServerFileMissing => Strings.Status_ServerFileMissing,
        FileState.PcFileMissing => workingFoldersOnNas ? Strings.Status_PcFileMissing_OnNas : Strings.Status_PcFileMissing,
        FileState.Conflict => Strings.Status_Conflict,
        FileState.Locked => Strings.Status_Locked,
        FileState.ServerUnavailable => Strings.Status_ServerUnavailable,
        FileState.WorkingFoldersUnavailable => workingFoldersOnNas ? Strings.Status_WorkingFoldersUnavailable_Nas : Strings.Status_WorkingFoldersUnavailable_Disk,
        _ => Strings.Status_Error,
    };

    /// <param name="withMirror">The folders of the NAS as a mirror too.</param>
    /// <param name="workingOnNas">The working folders (place PC) are shown on the NAS.</param>
    private static List<FolderLineViewModel> Lines(GroupFolders folders, bool withMirror, bool workingOnNas)
    {
        var lines = new List<FolderLineViewModel>();
        foreach (var place in withMirror ? new[] { FolderPlace.Server, FolderPlace.Pc, FolderPlace.Nas } : [FolderPlace.Server, FolderPlace.Pc])
        {
            var shownPlace = place == FolderPlace.Pc && workingOnNas ? FolderPlace.Nas : place;
            var first = true;
            foreach (var folder in folders.All.Where(f => f.Place == place && ShownKinds.Contains(f.Kind)))
            {
                lines.Add(new FolderLineViewModel(first ? FolderTexts.Place(shownPlace) : string.Empty, FolderTexts.Folder(folder.Kind), folder.Path ?? NoPath));
                first = false;
            }
        }
        return lines;
    }
}

/// <summary>Row of the log in the main window.</summary>
public sealed class LogEntryViewModel
{
    public LogEntryViewModel(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Level = entry.Level;
        Message = entry.Message;
        TimeText = entry.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public LogLevel Level { get; }

    public string TimeText { get; }

    public string Message { get; }
}
