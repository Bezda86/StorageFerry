// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// A folder group for the tests of the check, all in a <see cref="TempWorkspace"/> (CLAUDE.md, rule 8): the main folder
/// on the "server" with the files, the working folders on the "PC" (English folder names: Current, Working …) and the
/// state with baselines recorded the way the download of M3 will record them.
/// </summary>
internal sealed class CheckFixture : IDisposable
{
    public CheckFixture(params string[] fileNames)
    {
        Group = Ws.CreateGroup("UKÁZKA 1", false, fileNames);
        Settings = TempWorkspace.CreateSettings(Group);
    }

    public TempWorkspace Ws { get; } = new();

    public FolderGroup Group { get; }

    public AppSettings Settings { get; }

    public SyncStateData State { get; } = new();

    public IReadOnlyList<CheckItem> Items => CheckItem.ActiveFiles(Settings);

    public TrackedFile File(string name) => Group.Files.Single(file => file.FileName == name);

    public string ServerFile(string name) => Path.Combine(Group.ServerRoot, name);

    public string WorkingFolder => Path.Combine(Group.PcRoot, "Working");

    public string CurrentFolder => Path.Combine(Group.PcRoot, "Current");

    public string WorkingFile(string name) => Path.Combine(WorkingFolder, name);

    public string CurrentFile(string name) => Path.Combine(CurrentFolder, name);

    /// <summary>
    /// Like the download of M3: the version from the server goes to Current and Working with its time, and the baseline
    /// records the server (time, size, SHA-256) and both copies with the times read back from their folders.
    /// </summary>
    public void Download(string name) => Baselines.Download(Group, File(name), State);

    /// <summary>Records the baseline from the files as they are now.</summary>
    public void RecordBaseline(string name) => Baselines.Record(Group, File(name), State);

    /// <summary>The check with short limits; <paramref name="exists"/> replaces Directory.Exists of the roots and folders.</summary>
    public ServerSyncService Service(
        ICheckReader? reader = null,
        Func<string, bool>? exists = null,
        IProcessList? processes = null,
        TimeSpan? probeTimeout = null,
        TimeSpan? readTimeout = null,
        TimeProvider? clock = null) => CreateService(reader, exists, processes, probeTimeout, readTimeout, clock);

    /// <summary>The same for other fixtures.</summary>
    public static ServerSyncService CreateService(
        ICheckReader? reader = null,
        Func<string, bool>? exists = null,
        IProcessList? processes = null,
        TimeSpan? probeTimeout = null,
        TimeSpan? readTimeout = null,
        TimeProvider? clock = null) => new()
    {
        Reader = reader ?? new FileSystemCheckReader(),
        Processes = processes ?? new FakeProcessList(),
        ProbeTimeout = probeTimeout ?? TimeSpan.FromSeconds(5),
        ReadTimeout = readTimeout ?? TimeSpan.FromSeconds(5),
        Clock = clock ?? TimeProvider.System,
        NewRound = exists is null ? timeout => new ReachabilityCache(timeout) : timeout => new ReachabilityCache(timeout, exists),
    };

    public void Dispose() => Ws.Dispose();
}

/// <summary>
/// The disk of the tests with paths that hang: every read of a path under a hanging prefix waits until the test ends
/// (VPN or NAS gone during the check). Counts the SHA-256 that were computed, records the reads of locks and of the
/// Subject and can fail reads of chosen paths.
/// </summary>
internal sealed class HangingCheckReader : ICheckReader, IDisposable
{
    private readonly FileSystemCheckReader _disk = new();
    private readonly ConcurrentBag<string> _hanging = [];
    private readonly ConcurrentDictionary<string, Exception> _failing = new(StringComparer.OrdinalIgnoreCase);
    private readonly ManualResetEventSlim _release = new();
    private int _hashes;

    public int Hashes => _hashes;

    public ConcurrentQueue<string> Read { get; } = new();

    /// <summary>Every read of the content of a lock file, also one that failed.</summary>
    public ConcurrentQueue<string> Locks { get; } = new();

    /// <summary>Every read of the Subject of a document.</summary>
    public ConcurrentQueue<string> Subjects { get; } = new();

    /// <summary>Every look whether a folder is a link; they are not among <see cref="Read"/>.</summary>
    public ConcurrentQueue<string> LinkLooks { get; } = new();

    public void HangUnder(string prefix) => _hanging.Add(prefix);

    public void Fail(string path, Exception error) => _failing[path] = error;

    /// <summary>Reads of the path work again.</summary>
    public void Heal(string path) => _failing.TryRemove(path, out _);

    public FolderListing ListFolder(string folder) => Do(folder, () => _disk.ListFolder(folder));

    public FolderListing ListDirectory(string folder) => Do(folder, () => _disk.ListDirectory(folder));

    public FileFacts ReadFacts(string path) => Do(path, () => _disk.ReadFacts(path));

    public string ComputeHash(string path) => Do(path, () =>
    {
        Interlocked.Increment(ref _hashes);
        return _disk.ComputeHash(path);
    });

    public string? ReadSubject(string path)
    {
        Subjects.Enqueue(path);
        return Do(path, () => _disk.ReadSubject(path));
    }

    public byte[] ReadLockFile(string path)
    {
        Locks.Enqueue(path);
        return Do(path, () => _disk.ReadLockFile(path));
    }

    public bool IsLink(string folder)
    {
        LinkLooks.Enqueue(folder);
        return Do(folder, () => _disk.IsLink(folder), record: false);
    }

    public void Dispose()
    {
        _release.Set();
        _release.Dispose();
    }

    private T Do<T>(string path, Func<T> read, bool record = true)
    {
        if (record)
            Read.Enqueue(path);
        if (_failing.TryGetValue(path, out var error))
            throw error;
        if (_hanging.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            _release.Wait(TimeSpan.FromSeconds(30));
        return read();
    }
}

/// <summary>The disk for the check; a test changes only what it needs.</summary>
internal abstract class DiskCheckReader : ICheckReader
{
    private readonly FileSystemCheckReader _disk = new();

    public FolderListing ListFolder(string folder) => _disk.ListFolder(OnDisk(folder));

    public FolderListing ListDirectory(string folder) => _disk.ListDirectory(OnDisk(folder));

    public FileFacts ReadFacts(string path) => _disk.ReadFacts(OnDisk(path));

    public virtual string ComputeHash(string path) => _disk.ComputeHash(OnDisk(path));

    public string? ReadSubject(string path) => _disk.ReadSubject(OnDisk(path));

    public byte[] ReadLockFile(string path) => _disk.ReadLockFile(OnDisk(path));

    public bool IsLink(string folder) => _disk.IsLink(OnDisk(folder));

    /// <summary>Where the path really is.</summary>
    protected virtual string OnDisk(string path) => path;
}

/// <summary>
/// The disk of the tests with a link (junction or symbolic link) in one folder that is only in its listing, with the
/// attribute ReparsePoint. A real junction is created by <see cref="TempWorkspace.CreateJunction"/>.
/// </summary>
internal sealed class LinkingCheckReader(string folder, string linkName)
    : ForgedCheckReader(folder, new FolderEntry(linkName, 0, DateTime.UtcNow, FileAttributes.Directory | FileAttributes.ReparsePoint));

/// <summary>The disk of the tests with entries that are only in the listing of one folder, as a forged server may send them.</summary>
internal class ForgedCheckReader(string folder, params FolderEntry[] entries) : ICheckReader
{
    private readonly FileSystemCheckReader _disk = new();

    public FolderListing ListFolder(string path) => _disk.ListFolder(path);

    public FolderListing ListDirectory(string path)
    {
        var listing = _disk.ListDirectory(path);
        if (!string.Equals(path, folder, StringComparison.OrdinalIgnoreCase))
            return listing;

        var subfolders = entries.ToLookup(entry => entry.Attributes.HasFlag(FileAttributes.Directory));
        return new FolderListing(path, listing.Files.Concat(subfolders[false]), listing.Subfolders.Concat(subfolders[true]));
    }

    public FileFacts ReadFacts(string path) => _disk.ReadFacts(path);

    public string ComputeHash(string path) => _disk.ComputeHash(path);

    public string? ReadSubject(string path) => _disk.ReadSubject(path);

    public byte[] ReadLockFile(string path) => _disk.ReadLockFile(path);

    public bool IsLink(string path) => _disk.IsLink(path);
}

/// <summary>Directory.Exists for the roots and folders of the check, with folders that hang until the test ends or releases them.</summary>
internal sealed class HangingPaths : IDisposable
{
    private readonly ManualResetEventSlim _release = new();

    /// <summary>Folders under the prefix hang; their root (the disk of the workspace) answers.</summary>
    public Func<string, bool> Under(string prefix) => path =>
        path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? Hang() : Directory.Exists(path);

    /// <summary>Every root and folder hangs (no VPN and no NAS).</summary>
    public Func<string, bool> Everything() => _ => Hang();

    /// <summary>The hanging checks answer now (as missing).</summary>
    public void Release() => _release.Set();

    public void Dispose()
    {
        _release.Set();
        _release.Dispose();
    }

    private bool Hang()
    {
        _release.Wait(TimeSpan.FromSeconds(30));
        return false;
    }
}

/// <summary>A clock that always shows the same time.</summary>
internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Local;
}
