// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// A folder group with root folders on the "PC" and the "NAS" for the tests of the synchronization (docs/rozbor_m4.md,
/// 15), all in a <see cref="TempWorkspace"/> (CLAUDE.md, rule 8). English folder names: Current, Working, Backup,
/// Archive. Nothing is created on the NAS beforehand; the log, the saves of the state and the points are recorded.
/// </summary>
internal sealed class NasFixture : IDisposable
{
    /// <summary>A time well in the past for the files written by the tests.</summary>
    public static readonly DateTime Earlier = new(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc);

    /// <summary>A later save than <see cref="Earlier"/>.</summary>
    public static readonly DateTime Later = new(2026, 12, 13, 14, 20, 0, DateTimeKind.Utc);

    public NasFixture(params string[] fileNames)
    {
        Group = Ws.CreateGroup("UKÁZKA 1", true, fileNames);
        Settings = TempWorkspace.CreateSettings(Group);
        LogPath = Path.Combine(Ws.AppData, "log.txt");
        Log = new AppLog(LogPath);
        Log.EntryAdded += (_, entry) => Entries.Enqueue(entry);
    }

    public TempWorkspace Ws { get; } = new();

    public FolderGroup Group { get; }

    public AppSettings Settings { get; }

    public SyncStateData State { get; private set; } = new();

    public AppLog Log { get; }

    public string LogPath { get; }

    /// <summary>The lines of the window of the log (the lines only for log.txt are not here).</summary>
    public ConcurrentQueue<LogEntry> Entries { get; } = new();

    public IEnumerable<string> Messages => Entries.Select(entry => entry.Message);

    public FakeDriveLookup Drives { get; } = new();

    /// <summary>How many times the synchronization saved state.json.</summary>
    public int Saves { get; private set; }

    /// <summary>Points the synchronization went through, in order.</summary>
    public ConcurrentQueue<(OperationPoint Point, string Path)> Points { get; } = new();

    /// <summary>What happens at a point – an error or another program; nothing by default.</summary>
    public Action<OperationPoint, string>? OnPoint { get; set; }

    public TrackedFile File(string name) => Group.Files.Single(file => file.FileName == name);

    /// <summary>A path under the root folder of the group on the PC, e.g. Pc("Working", "Stav.ods").</summary>
    public string Pc(params string[] parts) => Path.Combine([Group.PcRoot, .. parts]);

    /// <summary>A path under the root folder of the group on the NAS.</summary>
    public string Nas(params string[] parts) => Path.Combine([Group.NasRoot, .. parts]);

    public void OnPc(string relativePath, string content, DateTime? savedUtc = null) => TempWorkspace.WriteFile(Pc(relativePath), content, savedUtc ?? Earlier);

    public void OnNas(string relativePath, string content, DateTime? savedUtc = null) => TempWorkspace.WriteFile(Nas(relativePath), content, savedUtc ?? Earlier);

    /// <summary>The same copy on the PC and on the NAS without any state (like the folders of the temporary mode).</summary>
    public void OnBoth(string relativePath, string content, DateTime? savedUtc = null)
    {
        OnPc(relativePath, content, savedUtc);
        OnNas(relativePath, content, savedUtc);
    }

    /// <summary>The same copy of a managed file on both sides with its state – as a synchronization leaves it.</summary>
    public void Synced(string folder, string fileName, string content, DateTime? savedUtc = null)
    {
        OnBoth(Path.Combine(folder, fileName), content, savedUtc);
        RecordFile(folder, fileName);
    }

    /// <summary>Records the state of the copy of a managed file on the NAS as it is now.</summary>
    public void RecordFile(string folder, string fileName)
    {
        var path = Nas(folder, fileName);
        State.Nas.Record(File(fileName).Id, folder == "Working" ? FolderKind.Working : FolderKind.Current, path, FactsOf(path));
    }

    /// <summary>Adds a managed folder to the group.</summary>
    public ManagedFolder AddFolder(string name = "Originals")
    {
        var folder = new ManagedFolder { Name = name };
        Group.ManagedFolders.Add(folder);
        return folder;
    }

    /// <summary>The same file of a managed folder on both sides with its state.</summary>
    public void SyncedInFolder(ManagedFolder folder, string relativePath, string content, DateTime? savedUtc = null)
    {
        OnBoth(Path.Combine(folder.Name, relativePath), content, savedUtc);
        State.Nas.GetFolder(folder.Id, Nas(folder.Name)).Files[relativePath] = FactsOf(Nas(folder.Name, relativePath));
    }

    /// <summary>Files of a managed folder on both sides with their state: "foto 01.jpg", "foto 02.jpg" … Returns their names.</summary>
    public List<string> SyncedPhotos(ManagedFolder folder, int count)
    {
        var names = Enumerable.Range(1, count).Select(number => $"foto {number:00}.jpg").ToList();
        foreach (var name in names)
            SyncedInFolder(folder, name, name);
        return names;
    }

    /// <summary>Overwrites the files of a managed folder on the PC at once, later than the last synchronization.</summary>
    public void OverwrittenOnPc(ManagedFolder folder, IEnumerable<string> names)
    {
        foreach (var name in names)
            OnPc(Path.Combine(folder.Name, name), "zašifrováno " + name, Later);
    }

    /// <summary>A new version of the file on the server, downloaded to the PC with its baseline.</summary>
    public void Downloaded(ManagedFolder folder, string relativePath, string content, DateTime? savedUtc = null)
    {
        TempWorkspace.WriteFile(Path.Combine(Group.ServerRoot, folder.Name, relativePath), content, savedUtc ?? Later);
        Baselines.DownloadFolderFile(Group, folder, relativePath, State);
    }

    public static NasCopyFacts FactsOf(string path) => new()
    {
        LastWriteUtc = System.IO.File.GetLastWriteTimeUtc(path),
        Length = new FileInfo(path).Length,
        Hash = FileOps.ComputeHash(path),
    };

    /// <summary>Another group with the same or another NAS in the workspace; the files are not created.</summary>
    public FolderGroup AddGroup(string name, string? nasRoot = null, params string[] fileNames)
    {
        var group = Ws.CreateGroup(name, true, fileNames);
        if (nasRoot is not null)
            group.NasRoot = nasRoot;
        Settings.Groups.Add(group);
        return group;
    }

    /// <summary>The service of the fixture for <see cref="SyncAsync"/>: one for the whole test, as the application has one.</summary>
    private NasSyncService? _service;

    /// <summary>The service with short limits and the hook at every point.</summary>
    public NasSyncService Service(ICheckReader? reader = null, Func<string, bool>? exists = null, TimeSpan? probeTimeout = null, TimeSpan? readTimeout = null, IFreshReader? freshReader = null, TimeProvider? clock = null) => new()
    {
        Reader = reader ?? new FileSystemCheckReader(),
        FreshReader = freshReader ?? new FileSystemFreshReader(),
        ProbeTimeout = probeTimeout ?? TimeSpan.FromSeconds(5),
        ReadTimeout = readTimeout ?? TimeSpan.FromSeconds(5),
        NoProgressTimeout = TimeSpan.FromSeconds(5),
        RenamePause = TimeSpan.FromMilliseconds(10),
        Clock = clock ?? TimeProvider.System,
        NewRound = exists is null ? timeout => new ReachabilityCache(timeout) : timeout => new ReachabilityCache(timeout, exists),
        Checkpoint = (point, path) =>
        {
            Points.Enqueue((point, path));
            OnPoint?.Invoke(point, path);
        },
    };

    /// <summary>The comparison alone; it must not write anything.</summary>
    public Task<NasPlan> CompareAsync(NasSyncService? service = null) =>
        (service ?? Service()).CompareAsync(Settings, State, cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>
    /// A whole synchronization; without a service with the one of the fixture. <paramref name="confirm"/> answers the
    /// question about a mass change; without it nobody confirms anything.
    /// </summary>
    public Task<NasSyncResult> SyncAsync(NasSyncTrigger trigger = NasSyncTrigger.Manual, NasSyncService? service = null, Func<NasMassChange, bool>? confirm = null) =>
        (service ?? (_service ??= Service())).SyncAsync(
            Settings, State, Drives, Log, SaveState, trigger,
            confirmMassChange: confirm is null ? null : folder => Task.FromResult(confirm(folder)),
            cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>The lines of the window of the log as "Warning: text"; the next call starts anew.</summary>
    public IReadOnlyList<string> TakeLog()
    {
        var lines = Entries.Select(entry => $"{entry.Level}: {entry.Message}").ToList();
        Entries.Clear();
        return lines;
    }

    /// <summary>All files on the NAS with their content, by the path relative to the root folder of the group.</summary>
    public SortedDictionary<string, string> FilesOnNas()
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(Group.NasRoot))
            return files;
        foreach (var path in Directory.GetFiles(Group.NasRoot, "*", SearchOption.AllDirectories))
            files[Path.GetRelativePath(Group.NasRoot, path)] = System.IO.File.ReadAllText(path);
        return files;
    }

    /// <summary>The paths whose content was read for the SHA-256 of the comparison.</summary>
    public IReadOnlyList<string> Hashed => Points.Where(point => point.Point == OperationPoint.NasHash).Select(point => point.Path).ToList();

    public void SaveState() => Saves++;

    /// <summary>The state written to state.json and read back, as after a restart of the application.</summary>
    public void RestartWithState()
    {
        var store = new AppDataStore(Ws.AppData);
        store.SaveState(State);
        State = store.LoadState(out _, out _);
    }

    /// <summary>Temporary files of the application anywhere in the workspace.</summary>
    public List<string> TempFilesLeft() =>
        Directory.GetFiles(Ws.Root, "*", SearchOption.AllDirectories)
            .Where(path => TempFiles.IsTempFileName(Path.GetFileName(path)))
            .ToList();

    public void Dispose() => Ws.Dispose();
}

/// <summary>Progress reported at once on the thread of the operation (Progress&lt;T&gt; posts it and loses the order).</summary>
internal sealed class DirectProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
