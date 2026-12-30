// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The roots – the server, the working folders – that do not answer in one operation with the managed folders or in its
/// preparation (M5), each with the reason for the user: nothing more is tried there until the end.
/// </summary>
internal class SilentRoots
{
    private readonly Dictionary<string, (UnavailableRoot Root, string Reason)> _silent = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What does not answer, for the log.</summary>
    public IEnumerable<UnavailableRoot> Roots => _silent.Values.Select(silent => silent.Root);

    /// <summary>The root of the path does not answer; returns the reason for the user.</summary>
    public string DoesNotAnswer(string path, RootPlace place, string reason)
    {
        if (ReachabilityCache.RootOf(path) is { } root)
            _silent.TryAdd(root, (new UnavailableRoot(root, place, StoppedAnswering: false), reason));
        return reason;
    }

    /// <summary>
    /// Why nothing of the folder can be copied: its working folders or its server have not answered already. Null when
    /// nothing is known about them – a folder that lies elsewhere is tried as usual.
    /// </summary>
    public string? ReasonFor(FolderCheckItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return ReasonOf(item.WorkingRoot!) ?? ReasonOf(item.ServerFolder!);
    }

    private string? ReasonOf(string path) =>
        ReachabilityCache.RootOf(path) is { } root && _silent.TryGetValue(root, out var silent) ? silent.Reason : null;
}

/// <summary>
/// What one download or upload leaves out in the managed folders because the server or the working folders do not answer
/// (M5): the folders with the numbers of their files that were not copied. The log gets one line for the whole operation,
/// not an error for every file.
/// </summary>
internal sealed class FolderOutage(AppLog log, bool upload) : SilentRoots
{
    private readonly List<(string Folder, string Reason, int Files)> _leftOut = [];

    /// <summary>The folder, or the rest of it, is not copied.</summary>
    /// <param name="folder">The name of the managed folder.</param>
    /// <param name="reason">What does not answer.</param>
    /// <param name="files">How many of its chosen files are left; with none the folder has no line.</param>
    public void LeaveOut(string folder, string reason, int files)
    {
        if (files > 0)
            _leftOut.Add((folder, reason, files));
    }

    /// <summary>One line for each reason – usually one – with all its folders, and the files into the summary of the operation.</summary>
    public void Write(OperationSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        foreach (var outage in _leftOut.GroupBy(folder => folder.Reason))
        {
            var names = FolderReport.Names(outage.Select(folder => folder.Folder).ToList());
            var files = outage.Sum(folder => folder.Files);
            log.Warning(TextFormat.Format(upload ? Strings.Log_Upload_NoAnswer : Strings.Log_Download_NoAnswer, names, files, outage.Key));
            summary.Skipped += files;
        }
    }
}
