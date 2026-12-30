// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;

namespace StorageFerry.ViewModels;

/// <summary>
/// Row of a managed folder in the main window (docs/rozbor_m3b.md, 5.2): the icon of a folder and its name, the group,
/// the summary badge, the numbers in the details (all of them in the tooltip of the details), "–" for the versions and
/// the last download or upload of the folder. The tooltip of the row shows the folder on the server, on the PC and on
/// the NAS. The window Folder files shows the files of the last check (<see cref="Result"/>).
/// </summary>
public sealed class ManagedFolderRowViewModel : MainRowViewModel
{
    private FolderCheckResult? _result;

    /// <param name="workingFoldersOnNas">Temporary mode: the side "PC" lies on the NAS and the NAS as a mirror is not used.</param>
    /// <param name="state">State of the folder for the column Last sync, or null.</param>
    public ManagedFolderRowViewModel(FolderGroup group, ManagedFolder folder, FolderNames names, bool workingFoldersOnNas = false, FolderSyncState? state = null)
        : this(new FolderCheckItem(group, folder, names, workingFoldersOnNas), state)
    {
    }

    private ManagedFolderRowViewModel(FolderCheckItem item, FolderSyncState? state)
        : base(
            item.Group,
            TextFormat.Format(Strings.Main_FolderRow_ToolTip, item.Name, item.GroupName),
            Lines(item),
            GroupFolders.For(item.Group, item.Names).HasNas,
            item.WorkingFoldersOnNas)
    {
        Item = item;
        ShowLastSync(state?.LastDownloadUtc, state?.LastUploadUtc);
    }

    /// <summary>The folder with its paths on the server, on the PC and on the NAS.</summary>
    public FolderCheckItem Item { get; }

    public ManagedFolder Folder => Item.Folder;

    public override Guid Id => Item.Folder.Id;

    public override string Name => Item.Name;

    public override bool IsFolder => true;

    /// <summary>The last check of the folder, or null before the first one.</summary>
    public FolderCheckResult? Result
    {
        get => _result;
        private set => SetProperty(ref _result, value);
    }

    /// <summary>Shows the result of the check and the state of the folder; <see cref="Result"/> changes last, so an open window Folder files sees the new texts.</summary>
    public void Apply(FolderCheckResult result, FolderSyncState? state)
    {
        ArgumentNullException.ThrowIfNull(result);

        StatusText = StatusTextOf(result.State, WorkingFoldersOnNas);
        Kind = result.Kind;
        Detail = DetailOf(result, WorkingFoldersOnNas);
        DetailToolTip = ToolTipOf(result, WorkingFoldersOnNas);
        ShowLastSync(state?.LastDownloadUtc, state?.LastUploadUtc);
        Result = result;
    }

    /// <summary>Text of the summary badge (5.2); the states with "PC" say "NAS" in the temporary mode.</summary>
    public static string StatusTextOf(ManagedFolderState state, bool workingFoldersOnNas) => state switch
    {
        ManagedFolderState.NotChecked => Strings.Status_NotChecked,
        ManagedFolderState.ModifiedNotChecked => workingFoldersOnNas ? Strings.Status_ModifiedNotChecked_OnNas : Strings.Status_ModifiedNotChecked,
        ManagedFolderState.WorkingFoldersUnavailable => workingFoldersOnNas ? Strings.Status_WorkingFoldersUnavailable_Nas : Strings.Status_WorkingFoldersUnavailable_Disk,
        ManagedFolderState.ServerUnavailable => Strings.Status_ServerUnavailable,
        ManagedFolderState.ServerFolderMissing => Strings.Status_ServerFileMissing,
        ManagedFolderState.Conflict => Strings.Status_Conflict,
        ManagedFolderState.DownloadAndUpload => Strings.FolderStatus_DownloadAndUpload,
        ManagedFolderState.ToDownload => Strings.FolderStatus_ToDownload,
        ManagedFolderState.ToUpload => Strings.FolderStatus_ToUpload,
        ManagedFolderState.Deleted => Strings.FolderStatus_Deleted,
        ManagedFolderState.Unchanged => Strings.Status_Ok,
        _ => Strings.Status_Error,
    };

    /// <summary>
    /// The column Details: before Check server the changes on the PC (4.6), after it "Files: 13 · from the server: 4 · …"
    /// without zeros (5.2); the sentence of the check for a folder that was not compared. At the end the sentence about a
    /// link in place of the folder (docs/rozbor_m4b.md, 3.1).
    /// </summary>
    public static string DetailOf(FolderCheckResult result, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.ServerChecked)
            return string.Join(" · ", Numbers(result, workingFoldersOnNas, withSkipped: false).Append(result.LinkDetail).Where(part => part.Length > 0));

        var sentence = result.State switch
        {
            ManagedFolderState.NotChecked => Strings.FolderWindow_NotChecked,
            ManagedFolderState.ModifiedNotChecked => TextFormat.Format(
                workingFoldersOnNas ? Strings.FolderDetails_PcOnly_OnNas : Strings.FolderDetails_PcOnly,
                result.Count(FolderFileState.NewOnPc),
                result.Count(FolderFileState.ChangedOnPc),
                result.Count(FolderFileState.DeletedOnPc)),
            _ => result.Detail,
        };
        var withMassChange = string.Join(" · ", new[] { sentence, MassChangeOf(result, workingFoldersOnNas) }.Where(part => part.Length > 0));
        return string.Join(" ", new[] { withMassChange, result.LinkDetail }.Where(part => part.Length > 0));
    }

    /// <summary>
    /// The tooltip of the details: the numbers with the skipped files, the sentence about a link in place of the folder,
    /// then each status with its number (5.2); for a folder that was not compared the same as the details.
    /// </summary>
    public static string ToolTipOf(FolderCheckResult result, bool workingFoldersOnNas)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!result.ServerChecked)
            return DetailOf(result, workingFoldersOnNas);

        // Each status with its number in the order of the window Folder files: what needs the user first.
        var lines = new List<string> { string.Join(" · ", Numbers(result, workingFoldersOnNas, withSkipped: true)) };
        if (result.LinkDetail.Length > 0)
            lines.Add(result.LinkDetail);
        foreach (var state in FolderFileRowViewModel.StateOrder)
        {
            var count = result.Count(state);
            if (count > 0)
                lines.Add(TextFormat.Format(Strings.Log_CheckSummaryItem, FolderFileRowViewModel.StatusTextOf(state, workingFoldersOnNas), count));
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static List<string> Numbers(FolderCheckResult result, bool workingFoldersOnNas, bool withSkipped)
    {
        var parts = new List<string> { TextFormat.Format(Strings.FolderDetails_Files, result.Files.Count) };
        if (MassChangeOf(result, workingFoldersOnNas) is { Length: > 0 } massChange)
            parts.Add(massChange);
        Add(parts, Strings.FolderDetails_FromServer, result.Count(FolderFileState.NewOnServer, FolderFileState.ChangedOnServer, FolderFileState.NotCompared));
        Add(parts, workingFoldersOnNas ? Strings.FolderDetails_FromPc_OnNas : Strings.FolderDetails_FromPc, result.Count(FolderFileState.NewOnPc, FolderFileState.ChangedOnPc));
        Add(parts, Strings.FolderDetails_Conflicts, result.Count(FolderFileState.Conflict));
        Add(parts, Strings.FolderDetails_Deleted, result.Count(FolderFileState.DeletedOnServer, FolderFileState.DeletedOnPc));
        Add(parts, Strings.FolderDetails_InUse, result.Count(FolderFileState.Locked));
        Add(parts, Strings.FolderDetails_Errors, result.Count(FolderFileState.Error));
        Add(parts, Strings.FolderDetails_NotTransferred, result.Count(FolderFileState.NotTransferred));
        if (withSkipped)
            Add(parts, Strings.FolderDetails_Skipped, result.Skipped);
        return parts;
    }

    /// <summary>"mass change: Server" – where too many files changed at once (CLAUDE.md, rule 12); empty without it.</summary>
    private static string MassChangeOf(FolderCheckResult result, bool workingFoldersOnNas)
    {
        var places = new List<string>();
        if (result.MassChangeOnServer is not null)
            places.Add(FolderTexts.Place(FolderPlace.Server));
        if (result.MassChangeOnPc is not null)
            places.Add(FolderTexts.Place(workingFoldersOnNas ? FolderPlace.Nas : FolderPlace.Pc));
        return places.Count == 0 ? string.Empty : TextFormat.Format(Strings.FolderDetails_MassChange, string.Join(", ", places));
    }

    private static void Add(List<string> parts, string format, int count)
    {
        if (count > 0)
            parts.Add(TextFormat.Format(format, count));
    }

    /// <summary>The tooltip of the row: the folder on the server, on the PC (in the temporary mode the NAS) and the mirror on the NAS.</summary>
    private static List<FolderLineViewModel> Lines(FolderCheckItem item)
    {
        var lines = new List<FolderLineViewModel>
        {
            new(FolderTexts.Place(FolderPlace.Server), string.Empty, item.ServerFolder ?? NoPath),
            new(FolderTexts.Place(item.WorkingFoldersOnNas ? FolderPlace.Nas : FolderPlace.Pc), string.Empty, item.PcFolder ?? NoPath),
        };
        if (item.NasFolder is not null)
            lines.Add(new(FolderTexts.Place(FolderPlace.Nas), string.Empty, item.NasFolder));
        return lines;
    }
}
