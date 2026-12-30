// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>What became of one file of a managed folder in the download or the upload.</summary>
internal enum FolderOutcomeKind
{
    /// <summary>The file was copied.</summary>
    Done,

    /// <summary>Only its baseline was saved (the same on both sides, 4.5).</summary>
    Baseline,

    Skipped,

    /// <summary>Skipped because the writer refused the target (CLAUDE.md, rules 10 and 11), not because something did not answer.</summary>
    Refused,

    Failed,
}

/// <summary>What became of one file and why it was skipped or failed (in the language of the application).</summary>
internal readonly record struct FolderOutcome(FolderOutcomeKind Kind, string? Reason)
{
    /// <summary>The file is there, or at least its baseline: what is new in the state is worth saving.</summary>
    public bool ChangedState => Kind is FolderOutcomeKind.Done or FolderOutcomeKind.Baseline;

    /// <summary>The server or the working folders may have stopped answering: worth asking them before the next file.</summary>
    public bool MayBeOutage => Kind is FolderOutcomeKind.Skipped or FolderOutcomeKind.Failed;

    public static FolderOutcome Done() => new(FolderOutcomeKind.Done, null);

    public static FolderOutcome Baseline() => new(FolderOutcomeKind.Baseline, null);

    public static FolderOutcome Skipped(string reason) => new(FolderOutcomeKind.Skipped, reason);

    public static FolderOutcome Refused(string reason) => new(FolderOutcomeKind.Refused, reason);

    public static FolderOutcome Failed(string reason) => new(FolderOutcomeKind.Failed, reason);
}

/// <summary>What a copied file was: new on the other side, changed (overwritten) or returned after a deletion.</summary>
internal enum FolderPart
{
    New,
    Changed,
    Returned,
}

/// <summary>
/// The log of one managed folder in the download or the upload (docs/rozbor_m3b.md, 10): the window gets the created
/// folders, one summary line, the baselines, the problems – at most <see cref="ServerSyncService.MaxFolderProblems"/>,
/// the rest only into log.txt – and the deleted files; log.txt gets each copied file too. The numbers go into the
/// summary of the operation (the baselines are not counted: nothing was copied).
/// </summary>
internal sealed class FolderReport(FolderCheckItem item, AppLog log, bool upload)
{
    private const int MaxNames = 10;

    private readonly List<string> _createdFolders = [];
    private readonly List<string> _createdSubfolders = [];
    private readonly List<(LogLevel Level, string Text)> _problems = [];
    private string? _unavailable;
    private int _new;
    private int _changed;
    private int _returned;
    private int _skipped;
    private int _failed;
    private int _deletedOnServer;
    private int _deletedOnPc;
    private int _notConfirmed;

    /// <summary>Files copied to the other side.</summary>
    public int Transferred => _new + _changed + _returned;

    public int Baselines { get; private set; }

    /// <summary>A folder created on the PC (in the temporary mode on the NAS): the managed folder itself and the folders above it by their full path, the subfolders in one line.</summary>
    public void Created(string folder)
    {
        var managed = PathRules.Normalize(item.PcFolder!);
        var path = PathRules.Normalize(folder);
        if (path.StartsWith(managed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            _createdSubfolders.Add(Path.GetRelativePath(managed, path));
        else
            _createdFolders.Add(path);
    }

    public void Add(string relativePath, FolderPart part, FolderOutcome outcome)
    {
        switch (outcome.Kind)
        {
            case FolderOutcomeKind.Done when part == FolderPart.New:
                _new++;
                break;
            case FolderOutcomeKind.Done when part == FolderPart.Changed:
                _changed++;
                break;
            case FolderOutcomeKind.Done:
                _returned++;
                break;
            case FolderOutcomeKind.Baseline:
                Baselines++;
                break;
            case FolderOutcomeKind.Skipped:
            case FolderOutcomeKind.Refused:
                _skipped++;
                _problems.Add((LogLevel.Warning, Problem(relativePath, outcome.Reason)));
                break;
            default:
                _failed++;
                _problems.Add((LogLevel.Error, Problem(relativePath, outcome.Reason)));
                break;
        }
    }

    /// <summary>
    /// The file at which the server or the working folders stopped answering: what exactly happened to it goes only to
    /// log.txt, the window gets it with the rest of the folder (<see cref="FolderOutage"/>), which counts it too.
    /// </summary>
    public void StoppedAt(string relativePath, FolderOutcome outcome) =>
        FileOnly(outcome.Kind == FolderOutcomeKind.Failed ? LogLevel.Error : LogLevel.Warning, Problem(relativePath, outcome.Reason));

    /// <summary>The managed folder is not on the server (upload): none of its chosen files was copied.</summary>
    public void Unavailable(string reason, int files)
    {
        _unavailable = reason;
        _skipped += files;
    }

    /// <summary>A mass change nobody confirmed: its files were left out (CLAUDE.md, rule 12).</summary>
    public void NotConfirmed(int files)
    {
        _notConfirmed = files;
        _skipped += files;
    }

    /// <summary>Files deleted on one side and not returned: only reported (9.2).</summary>
    public void Deleted(int onServer, int onPc)
    {
        _deletedOnServer = onServer;
        _deletedOnPc = onPc;
    }

    /// <summary>A line only for log.txt (each copied file).</summary>
    public void FileOnly(LogLevel level, string message) => log.FileOnly(level, message);

    /// <summary>The lines of the folder into the log and its numbers into the summary of the operation.</summary>
    public void Write(OperationSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var name = item.Name;
        var onNas = item.WorkingFoldersOnNas;

        foreach (var folder in _createdFolders)
            log.Info(TextFormat.Format(Strings.Log_FolderCreated, folder));
        if (_createdSubfolders.Count > 0)
            log.Info(TextFormat.Format(onNas ? Strings.Log_FolderCreatedOnPc_OnNas : Strings.Log_FolderCreatedOnPc, name, Names(_createdSubfolders)));

        if (_unavailable is not null)
            log.Warning(TextFormat.Format(upload ? Strings.Log_Upload_Skipped : Strings.Log_Download_Skipped, name, _unavailable));
        if (_notConfirmed > 0)
            log.Warning(TextFormat.Format(Strings.Log_MassChangeNotConfirmed, name, _notConfirmed));

        var parts = new List<string>();
        if (_new > 0)
            parts.Add(TextFormat.Format(Strings.Log_Part_New, _new));
        if (_changed > 0)
            parts.Add(TextFormat.Format(upload ? Strings.Log_Part_Overwritten : Strings.Log_Part_Changed, _changed));
        if (_returned > 0)
            parts.Add(TextFormat.Format(Strings.Log_Part_Returned, _returned));
        if (parts.Count > 0)
            log.Success(TextFormat.Format(upload ? Strings.Log_FolderUploaded : Strings.Log_FolderDownloaded, name, string.Join(", ", parts), upload ? item.ServerFolder : item.PcFolder));
        if (Baselines > 0)
            log.Info(TextFormat.Format(Strings.Log_FolderBaselines, name, Baselines));

        for (var index = 0; index < _problems.Count; index++)
        {
            var (level, text) = _problems[index];
            if (index < ServerSyncService.MaxFolderProblems)
                log.Add(level, text);
            else
                log.FileOnly(level, text);
        }
        if (_problems.Count > ServerSyncService.MaxFolderProblems)
            log.Warning(TextFormat.Format(Strings.Log_FolderMore, name, _problems.Count - ServerSyncService.MaxFolderProblems));

        if (_deletedOnServer > 0)
            log.Info(TextFormat.Format(onNas ? Strings.Log_FolderDeletedOnServer_OnNas : Strings.Log_FolderDeletedOnServer, name, _deletedOnServer));
        if (_deletedOnPc > 0)
            log.Info(TextFormat.Format(onNas ? Strings.Log_FolderDeletedOnPc_OnNas : Strings.Log_FolderDeletedOnPc, name, _deletedOnPc));

        summary.Done += Transferred;
        summary.Skipped += _skipped;
        summary.Failed += _failed;
    }

    private string Problem(string relativePath, string? reason) =>
        TextFormat.Format(upload ? Strings.Log_FolderNotUploaded : Strings.Log_FolderNotDownloaded, item.Name, relativePath, reason ?? string.Empty);

    /// <summary>At most 10 names, then "and 3 more".</summary>
    internal static string Names(IReadOnlyList<string> names)
    {
        var text = string.Join(", ", names.Take(MaxNames));
        return names.Count > MaxNames ? text + " " + TextFormat.Format(Strings.Log_Unmanaged_More, names.Count - MaxNames) : text;
    }
}
