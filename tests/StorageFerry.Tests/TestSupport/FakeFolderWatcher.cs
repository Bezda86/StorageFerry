// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// A watcher of a folder whose events come only from the test: Windows watches an empty folder instead, so nothing
/// depends on when the real events arrive.
/// </summary>
internal sealed class FakeFolderWatcher(string folder, string quietFolder) : FileSystemWatcher(quietFolder)
{
    public string Folder { get; } = folder;

    public bool IsDisposed { get; private set; }

    public void Save(string relativePath) => OnChanged(new FileSystemEventArgs(WatcherChangeTypes.Changed, Folder, relativePath));

    public void Create(string relativePath) => OnCreated(new FileSystemEventArgs(WatcherChangeTypes.Created, Folder, relativePath));

    public void Rename(string from, string to) => OnRenamed(new RenamedEventArgs(WatcherChangeTypes.Renamed, Folder, to, from));

    public void Fail(Exception error) => OnError(new ErrorEventArgs(error));

    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        base.Dispose(disposing);
    }
}

/// <summary>Creates the watchers for a <see cref="ChangeWatcher"/> and finds the current one of a folder.</summary>
internal sealed class FakeFolderWatchers
{
    private readonly string _quietFolder;
    private readonly List<FakeFolderWatcher> _all = [];

    public FakeFolderWatchers(TempWorkspace workspace) =>
        _quietFolder = Directory.CreateDirectory(Path.Combine(workspace.Root, "quiet")).FullName;

    /// <summary>Folders whose watching Windows refuses.</summary>
    public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

    public const string RefusedReason = "Windows sledování odmítla.";

    /// <summary>All watchers ever created, the oldest first.</summary>
    public IReadOnlyList<FakeFolderWatcher> All => _all;

    public FileSystemWatcher Create(string folder)
    {
        if (Refused.Contains(folder))
            throw new IOException(RefusedReason);

        var watcher = new FakeFolderWatcher(folder, _quietFolder);
        _all.Add(watcher);
        return watcher;
    }

    /// <summary>The watcher of the folder that is in use.</summary>
    public FakeFolderWatcher Of(string folder) =>
        _all.Last(watcher => !watcher.IsDisposed && string.Equals(watcher.Folder, folder, StringComparison.OrdinalIgnoreCase));
}
