// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;
using StorageFerry.Localization;

namespace StorageFerry.Core.Models;

/// <summary>
/// A file in the window of the download (docs/rozbor_m3.md, 2.1; reference: DownloadPlanItem): whether it can be
/// downloaded, whether it is checked by default, whether it overwrites a working copy with changes, and the sentences of
/// the window in the language of the application.
/// </summary>
public sealed class DownloadPlanItem
{
    public required CheckItem Item { get; init; }

    /// <summary>The check of the preparation – the status of the badge.</summary>
    public required FileCheckResult Check { get; init; }

    /// <summary>Why the file cannot be downloaded (red in the window), or null.</summary>
    public string? Blocked { get; init; }

    public bool CanDownload => Blocked is null;

    /// <summary>Checked when the window opens (table 2.1).</summary>
    public bool SelectedByDefault { get; init; }

    /// <summary>The working copy has another content (modified, or without a baseline): only with the question, saved to Backup first.</summary>
    public bool OverwritesChanges { get; init; }

    /// <summary>The working copy has the same content as the file on the server: no backup, no question.</summary>
    public bool WorkingSameAsServer { get; init; }

    /// <summary>The facts of the working copy at the preparation; another file there later is not overwritten without the question.</summary>
    public FileFacts WorkingAtPlan { get; init; }

    /// <summary>Sentences of the window (normal color).</summary>
    public IReadOnlyList<string> Lines { get; init; } = [];

    /// <summary>The warning of the window (orange), or null.</summary>
    public string? Warning { get; init; }
}

/// <summary>The preparation of the download: the files in the order of the main window and the round of the check behind it.</summary>
public sealed record DownloadPlan(IReadOnlyList<DownloadPlanItem> Items, CheckRoundResult Round)
{
    /// <summary>The managed folders after the files (docs/rozbor_m3b.md, 6.1), in the order of the settings.</summary>
    public IReadOnlyList<FolderDownloadItem> Folders { get; init; } = [];
}

/// <summary>
/// A file in the window of the confirmation of the upload (docs/rozbor_m3.md, 2.2; reference: UploadCandidate): both writes
/// to the server with the name of the backup, or the reason why it cannot be uploaded.
/// </summary>
public sealed class UploadCandidate
{
    public required CheckItem Item { get; init; }

    public required FileCheckResult Check { get; init; }

    /// <summary>Why the file cannot be uploaded (red in the window), or null.</summary>
    public string? Blocked { get; init; }

    public bool CanUpload => Blocked is null;

    /// <summary>The file is not on the server yet: the upload creates it, there is no backup on the server.</summary>
    public bool IsNewOnServer { get; init; }

    /// <summary>Where the previous version goes in the Backup on the server (planned; the upload decides again).</summary>
    public string? ServerBackupPath { get; init; }

    /// <summary>A backup with the same content is already there: no new copy.</summary>
    public bool ServerBackupExists { get; init; }

    /// <summary>The writes to the server and the versions, in the language of the application.</summary>
    public IReadOnlyList<string> Lines { get; init; } = [];
}

/// <summary>The preparation of the upload: the files to show and the time it ended (the check right before the write waits for it, 5.2).</summary>
public sealed record UploadPlan(IReadOnlyList<UploadCandidate> Items, CheckRoundResult Round, DateTime PreparedAtUtc)
{
    /// <summary>
    /// The managed folders with something to upload or that cannot be uploaded (docs/rozbor_m3b.md, 7.1), in the order of
    /// the settings; a folder without changes is not shown.
    /// </summary>
    public IReadOnlyList<FolderUploadItem> Folders { get; init; } = [];

    /// <summary>Nothing to open the window for: no file with changes and at most files that are never transferred (a message instead).</summary>
    public bool IsEmpty => Items.Count == 0 && !Folders.Any(folder => folder.OpensWindow);
}

/// <summary>What the operation is doing, for the bottom bar.</summary>
public enum OperationPhase
{
    /// <summary>Downloading or uploading the file of the number.</summary>
    Working,

    /// <summary>Waiting for the check right before the write to the server (docs/rozbor_m3.md, 5.2).</summary>
    FinalCheck,
}

/// <summary>
/// Progress of the download or the upload: the number of the file in the whole operation (from 1), the phase and the
/// managed folder of the file ("Downloading… Originals 35 of 120", docs/rozbor_m3b.md, 10); null for a managed file.
/// </summary>
public readonly record struct OperationProgress(int Number, OperationPhase Phase, string? Folder = null);

/// <summary>Summary of the download or the upload (reference: OperationSummary).</summary>
public sealed class OperationSummary
{
    public int Done { get; set; }

    public int Skipped { get; set; }

    public int Failed { get; set; }

    /// <summary>The check of the working folders before the first write failed: nothing was written (10.1).</summary>
    public bool NotStarted { get; set; }

    /// <summary>"done 3, skipped 1" in the language of the application; zeros are left out (reference).</summary>
    public string Text
    {
        get
        {
            var parts = new List<string>();
            if (Done > 0 || (Skipped == 0 && Failed == 0))
                parts.Add(TextFormat.Format(Strings.Log_Summary_Done, Done));
            if (Skipped > 0)
                parts.Add(TextFormat.Format(Strings.Log_Summary_Skipped, Skipped));
            if (Failed > 0)
                parts.Add(TextFormat.Format(Strings.Log_Summary_Failed, Failed));
            return string.Join(", ", parts);
        }
    }

    /// <summary>The level of the summary in the log: an error, a skipped file, or all done.</summary>
    public LogLevel Level => Failed > 0 || NotStarted ? LogLevel.Error : Skipped > 0 ? LogLevel.Warning : LogLevel.Success;
}
