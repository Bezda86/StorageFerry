// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;

namespace StorageFerry.Core.Models;

/// <summary>What the download does with a file of a managed folder (docs/rozbor_m3b.md, 6.1).</summary>
public enum FolderDownloadAction
{
    /// <summary>New on the server: a new file on the PC, created without an overwrite; missing folders are created.</summary>
    New,

    /// <summary>Changed on the server: overwrites the copy on the PC that still matches its baseline, without a backup.</summary>
    Changed,

    /// <summary>Deleted on the PC: copied back only when the user checks it (9.2), as a new file without an overwrite.</summary>
    Return,

    /// <summary>The same on both sides without a (current) baseline, or the same content after the comparison: only the baseline is saved (4.5).</summary>
    Baseline,

    /// <summary>Cannot be downloaded: a conflict, the copy on the PC is open, never transferred, an error (grey in the window with the reason).</summary>
    Blocked,
}

/// <summary>A file of a managed folder in the window of the download and what the download does with it.</summary>
public sealed class FolderDownloadFile
{
    public required FolderFileResult File { get; init; }

    public required FolderDownloadAction Action { get; init; }

    /// <summary>Path from the managed folder, e.g. "SKLEP\Nabídka 2026-040.pdf".</summary>
    public string RelativePath => File.RelativePath;

    /// <summary>Why the file cannot be downloaded (red in the window, the reason in the log), or null.</summary>
    public string? Blocked { get; init; }

    /// <summary>Blocked as a conflict (changed on both sides, or another content): the log says it briefly (10).</summary>
    public bool IsConflict { get; init; }

    /// <summary>Blocked because it is never transferred (CLAUDE.md, rule 11): the check has already reported it, so it does not count as skipped.</summary>
    public bool NotTransferred => File.State == FolderFileState.NotTransferred;

    /// <summary>A sentence for the window: the file on the server is open, the last saved version is downloaded.</summary>
    public string? Note { get; init; }

    /// <summary>The SHA-256 of both sides of a file Not compared with the same content, computed by the preparation (6.2).</summary>
    public string? Hash { get; init; }

    /// <summary>
    /// Checked when the window opens (6.1): a new file, and a changed one unless too many changed at once (CLAUDE.md, rule
    /// 12); a deleted file is returned only when the user checks it.
    /// </summary>
    public bool SelectedByDefault { get; init; }

    /// <summary>Relative folders on the PC the file needs and that are missing, from the top (empty directly in the managed folder).</summary>
    public IReadOnlyList<string> NewFolders { get; init; } = [];
}

/// <summary>
/// A managed folder in the window of the download (docs/rozbor_m3b.md, 6.1): its files with what happens to them, or the
/// reason why the folder cannot be downloaded at all (unavailable, missing on the server, an error).
/// </summary>
public sealed class FolderDownloadItem
{
    public required FolderCheckItem Item { get; init; }

    /// <summary>The check of the preparation – the badge of the folder.</summary>
    public required FolderCheckResult Check { get; init; }

    /// <summary>Why nothing of the folder can be downloaded (red in the window), or null.</summary>
    public string? Blocked { get; init; }

    public bool CanDownload => Blocked is null;

    /// <summary>The files the window shows and the files that only get their baseline, sorted by the relative path.</summary>
    public IReadOnlyList<FolderDownloadFile> Files { get; init; } = [];

    /// <summary>The managed folder is not on the PC yet: the first download creates it.</summary>
    public bool PcFolderMissing { get; init; }

    /// <summary>Files deleted on the server since their baseline – the copies on the PC stay; for the log (9.2).</summary>
    public int DeletedOnServer { get; init; }

    /// <summary>Too many files changed on the server at once, so the changed files are not checked and the window says why; or null.</summary>
    public MassChange? MassChange { get; init; }

    /// <summary>Something to download or to save: the folder is not grey with "Nothing new on the server".</summary>
    public bool HasWork => Files.Any(file => file.Action != FolderDownloadAction.Blocked);

    public int Count(FolderDownloadAction action) => Files.Count(file => file.Action == action);
}

/// <summary>The files of a managed folder chosen in the window of the download, the baselines included.</summary>
/// <param name="Folder">The folder as the window showed it.</param>
/// <param name="Files">The chosen files.</param>
/// <param name="MassChangeConfirmed">The user answered Yes to the question about <see cref="MassChange"/>.</param>
public sealed record FolderDownloadChoice(FolderDownloadItem Folder, IReadOnlyList<FolderDownloadFile> Files, bool MassChangeConfirmed = false)
{
    /// <summary>
    /// So many copies would be overwritten in this one download that the user has to confirm it, or null; without the answer
    /// the download leaves the changed files out (CLAUDE.md, rule 12).
    /// </summary>
    public MassChange? MassChange => MassChange.Of(Files.Count(file => file.Action == FolderDownloadAction.Changed), Folder.Check.Known);

    /// <summary>The same choice without the files that would overwrite a copy.</summary>
    public FolderDownloadChoice WithoutChanged() => this with { Files = Files.Where(file => file.Action != FolderDownloadAction.Changed).ToList() };
}

/// <summary>What the upload does with a file of a managed folder (docs/rozbor_m3b.md, 7.1).</summary>
public enum FolderUploadAction
{
    /// <summary>New on the PC: a new file on the server, created without an overwrite; missing subfolders are created.</summary>
    New,

    /// <summary>Changed on the PC: overwrites the file on the server that still matches its baseline, without a backup.</summary>
    Changed,

    /// <summary>Deleted on the server: uploaded back only when the user checks it (9.2), as a new file without an overwrite.</summary>
    Return,

    /// <summary>The same on both sides without a (current) baseline: only the baseline is saved (4.5).</summary>
    Baseline,

    /// <summary>Cannot be uploaded: a conflict, open on the server or on the PC, never transferred, an error (grey in the window with the reason).</summary>
    Blocked,
}

/// <summary>A file of a managed folder in the window of the upload and what the upload does with it.</summary>
public sealed class FolderUploadFile
{
    public required FolderFileResult File { get; init; }

    public required FolderUploadAction Action { get; init; }

    /// <summary>Path from the managed folder, e.g. "Rýmy\Nová\Nabídka R-12.pdf".</summary>
    public string RelativePath => File.RelativePath;

    /// <summary>Why the file cannot be uploaded (red in the window, the reason in the log), or null.</summary>
    public string? Blocked { get; init; }

    /// <summary>Blocked as a conflict: the log says it briefly (10).</summary>
    public bool IsConflict { get; init; }

    /// <summary>Blocked because it is never transferred (CLAUDE.md, rule 11): the check has already reported it, so it does not count as skipped.</summary>
    public bool NotTransferred => File.State == FolderFileState.NotTransferred;

    /// <summary>The file on the server the upload writes (the tooltip of the window).</summary>
    public required string Target { get; init; }

    /// <summary>A grey note of the window: when an overwritten file was saved on the PC (7.1) and that the copy is a file from the internet (docs/rozbor_m4c.md, 4.1), or null.</summary>
    public string? Note { get; init; }

    /// <summary>
    /// Checked when the window opens (7.1): a new file, and a changed one unless too many changed at once (CLAUDE.md, rule
    /// 12); a file deleted on the server is returned only when the user checks it.
    /// </summary>
    public bool SelectedByDefault { get; init; }

    /// <summary>
    /// Relative subfolders on the server the file needs and that are missing, from the top: the window shows them and
    /// the upload creates only these (CLAUDE.md, rule 2).
    /// </summary>
    public IReadOnlyList<string> NewFolders { get; init; } = [];
}

/// <summary>
/// A managed folder in the window of the upload (docs/rozbor_m3b.md, 7.1): its files with what happens to them, or the
/// reason why nothing of it can be uploaded (unavailable, missing on the server – StorageFerry does not create it, an error).
/// </summary>
public sealed class FolderUploadItem
{
    public required FolderCheckItem Item { get; init; }

    /// <summary>The check of the preparation – the badge of the folder.</summary>
    public required FolderCheckResult Check { get; init; }

    /// <summary>Why nothing of the folder can be uploaded (red in the window), or null.</summary>
    public string? Blocked { get; init; }

    public bool CanUpload => Blocked is null;

    /// <summary>The files the window shows and the files that only get their baseline, sorted by the relative path.</summary>
    public IReadOnlyList<FolderUploadFile> Files { get; init; } = [];

    /// <summary>Files deleted on the PC since their baseline – the files on the server stay; for the log (9.2).</summary>
    public int DeletedOnPc { get; init; }

    /// <summary>Too many files changed on the PC at once, so the changed files are not checked and the window says why; or null.</summary>
    public MassChange? MassChange { get; init; }

    /// <summary>Something to upload: a new, changed or deleted file (a folder with only baselines is not shown).</summary>
    public bool HasWork => Files.Any(file => file.Action is FolderUploadAction.New or FolderUploadAction.Changed or FolderUploadAction.Return);

    /// <summary>
    /// A reason to open the window. Files that are never transferred are none (CLAUDE.md, rule 11), they would open it with
    /// every upload for ever; the window shows them with their reason when something else opens it.
    /// </summary>
    public bool OpensWindow => !CanUpload || HasWork || Files.Any(file => file.Action == FolderUploadAction.Blocked && !file.NotTransferred);

    public int Count(FolderUploadAction action) => Files.Count(file => file.Action == action);
}

/// <summary>The files of a managed folder chosen in the window of the upload, the baselines included.</summary>
/// <param name="Folder">The folder as the window showed it.</param>
/// <param name="Files">The chosen files.</param>
/// <param name="MassChangeConfirmed">The user answered Yes to the question about <see cref="MassChange"/>.</param>
public sealed record FolderUploadChoice(FolderUploadItem Folder, IReadOnlyList<FolderUploadFile> Files, bool MassChangeConfirmed = false)
{
    /// <summary>
    /// So many files on the server would be overwritten in this one upload that the user has to confirm it, or null; without
    /// the answer the upload leaves the changed files out (CLAUDE.md, rule 12).
    /// </summary>
    public MassChange? MassChange => MassChange.Of(Files.Count(file => file.Action == FolderUploadAction.Changed), Folder.Check.Known);

    /// <summary>The same choice without the files that would overwrite one on the server.</summary>
    public FolderUploadChoice WithoutChanged() => this with { Files = Files.Where(file => file.Action != FolderUploadAction.Changed).ToList() };
}
