// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>
/// The comparison of one file of a managed folder (docs/rozbor_m3b.md, 4.4 and 4.5).
/// </summary>
/// <param name="State">Status by the tables; never <see cref="FolderFileState.Locked"/> or <see cref="FolderFileState.Error"/>.</param>
/// <param name="ServerChanged">The file on the server differs from the baseline in its size or time.</param>
/// <param name="PcChanged">The copy on the PC differs from the baseline in its size or time and in its SHA-256.</param>
/// <param name="HasBaseline">The file has a (complete) baseline.</param>
/// <param name="NeedsBaseline">The same on both sides, but without a baseline or with an old one: the next operation saves it.</param>
public readonly record struct FolderComparison(FolderFileState State, bool ServerChanged, bool PcChanged, bool HasBaseline, bool NeedsBaseline)
{
    /// <summary>A file deleted on one side was saved again on the other side since its baseline (4.4).</summary>
    public bool ChangedOnOtherSide => State switch
    {
        FolderFileState.DeletedOnServer => PcChanged,
        FolderFileState.DeletedOnPc => ServerChanged,
        _ => false,
    };
}

/// <summary>
/// Pure functions of the comparison of managed folders without any read (docs/rozbor_m3b.md, 4.4, 4.5 and 5.2): the
/// listings of both sides, the baselines and the SHA-256 of the copies on the PC give the status of each file and the
/// summary of the folder. The server is compared by its size and time only (its content is never read by the check);
/// the copy on the PC is changed only when its size or time differs from the baseline and its SHA-256 too.
/// </summary>
public static class FolderComparer
{
    /// <summary>
    /// The SHA-256 of the copy on the PC is needed: it has a baseline and its size or time (within 2 s) differs from it.
    /// Otherwise the copy is unchanged without reading its content.
    /// </summary>
    public static bool NeedsPcHash(FolderEntry? pc, FolderFileBaseline? baseline) =>
        pc is not null && baseline is not null && !SameFacts(pc, baseline.PcLength, baseline.PcLastWriteUtc);

    /// <summary>
    /// The file on the server and on the PC with its baseline (tables 4.4 and 4.5). <paramref name="pcHash"/> is the
    /// SHA-256 of the copy on the PC when <see cref="NeedsPcHash"/> says so; a hash that is not known counts as changed,
    /// so a copy on the PC is never taken for unchanged by mistake.
    /// </summary>
    public static FolderComparison Compare(FolderEntry? server, FolderEntry? pc, FolderFileBaseline? baseline, string? pcHash)
    {
        if (server is null && pc is null)
            throw new ArgumentException("The file is neither on the server nor on the PC.", nameof(server));

        if (baseline is null)
        {
            if (pc is null)
                return new(FolderFileState.NewOnServer, false, false, false, false);
            if (server is null)
                return new(FolderFileState.NewOnPc, false, false, false, false);
            return Takeover(server, pc);
        }

        var serverChanged = server is not null && !SameFacts(server, baseline.ServerLength, baseline.ServerLastWriteUtc);
        var pcDiffers = NeedsPcHash(pc, baseline);
        var pcChanged = pcDiffers && !string.Equals(pcHash, baseline.Hash, StringComparison.OrdinalIgnoreCase);

        if (pc is null)
            return new(FolderFileState.DeletedOnPc, serverChanged, false, true, false);
        if (server is null)
            return new(FolderFileState.DeletedOnServer, false, pcChanged, true, false);

        if (!serverChanged && !pcChanged)
            return new(FolderFileState.Unchanged, false, false, true, NeedsBaseline: pcDiffers);
        if (!pcChanged)
            return new(FolderFileState.ChangedOnServer, true, false, true, false);
        if (!serverChanged)
            return new(FolderFileState.ChangedOnPc, false, true, true, false);

        // Changed on both sides: the same size and time now = made the same by hand or saved before a crash (4.4).
        var state = BothSides(server, pc);
        return new(state, true, true, true, NeedsBaseline: state == FolderFileState.Unchanged);
    }

    /// <summary>
    /// The check on the PC only (4.6): the copy against its baseline, the server is not read. A copy without a baseline
    /// counts as new, a baseline without a copy as deleted, a copy that matches its baseline as not checked.
    /// </summary>
    public static FolderComparison CompareLocal(FolderEntry? pc, FolderFileBaseline? baseline, string? pcHash)
    {
        if (baseline is null)
        {
            return pc is null
                ? throw new ArgumentException("The file has neither a copy on the PC nor a baseline.", nameof(pc))
                : new(FolderFileState.NewOnPc, false, false, false, false);
        }

        if (pc is null)
            return new(FolderFileState.DeletedOnPc, false, false, true, false);

        var pcChanged = NeedsPcHash(pc, baseline) && !string.Equals(pcHash, baseline.Hash, StringComparison.OrdinalIgnoreCase);
        return pcChanged
            ? new(FolderFileState.ChangedOnPc, false, true, true, false)
            : new(FolderFileState.NotChecked, false, false, true, false);
    }

    /// <summary>
    /// The summary of a compared folder (5.2, rows 4–9): conflict, then download and upload, download, upload, deleted
    /// files, unchanged. Files in use and with an error do not change it – their number is in the details.
    /// </summary>
    public static ManagedFolderState Summarize(IEnumerable<FolderFileState> states)
    {
        ArgumentNullException.ThrowIfNull(states);

        var found = states.ToHashSet();
        if (found.Contains(FolderFileState.Conflict))
            return ManagedFolderState.Conflict;

        var download = found.Overlaps([FolderFileState.NewOnServer, FolderFileState.ChangedOnServer, FolderFileState.NotCompared]);
        var upload = found.Overlaps([FolderFileState.NewOnPc, FolderFileState.ChangedOnPc]);
        if (download && upload)
            return ManagedFolderState.DownloadAndUpload;
        if (download)
            return ManagedFolderState.ToDownload;
        if (upload)
            return ManagedFolderState.ToUpload;
        if (found.Overlaps([FolderFileState.DeletedOnServer, FolderFileState.DeletedOnPc]))
            return ManagedFolderState.Deleted;
        return ManagedFolderState.Unchanged;
    }

    /// <summary>The summary of the check on the PC only (4.6): modified on the PC when a file is new, changed or deleted there.</summary>
    public static ManagedFolderState SummarizeLocal(IEnumerable<FolderFileState> states)
    {
        ArgumentNullException.ThrowIfNull(states);

        return states.Any(state => state is FolderFileState.NewOnPc or FolderFileState.ChangedOnPc or FolderFileState.DeletedOnPc)
            ? ManagedFolderState.ModifiedNotChecked
            : ManagedFolderState.NotChecked;
    }

    /// <summary>Both files without a baseline (4.5): the same size and time = the same file; the same size = not compared; else conflict.</summary>
    private static FolderComparison Takeover(FolderEntry server, FolderEntry pc)
    {
        var state = BothSides(server, pc);
        return new(state, false, false, false, NeedsBaseline: state == FolderFileState.Unchanged);
    }

    private static FolderFileState BothSides(FolderEntry server, FolderEntry pc)
    {
        if (server.Length != pc.Length)
            return FolderFileState.Conflict;
        return FileOps.TimesEqual(server.LastWriteTimeUtc, pc.LastWriteTimeUtc) ? FolderFileState.Unchanged : FolderFileState.NotCompared;
    }

    private static bool SameFacts(FolderEntry entry, long? length, DateTime? lastWriteUtc) =>
        length == entry.Length && lastWriteUtc is { } recorded && FileOps.TimesEqual(recorded, entry.LastWriteTimeUtc);
}
