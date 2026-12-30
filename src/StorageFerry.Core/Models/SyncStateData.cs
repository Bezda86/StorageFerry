// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.Json.Serialization;

namespace StorageFerry.Core.Models;

/// <summary>
/// State of one file against the server – the baseline recorded at the last download or upload.
/// </summary>
public sealed class FileSyncState
{
    /// <summary>Time of the last change of the file on the server at the moment of the download or upload.</summary>
    public DateTime? ServerLastWriteUtc { get; set; }

    /// <summary>Size of the file on the server at the moment of the download or upload.</summary>
    public long? ServerLength { get; set; }

    /// <summary>SHA-256 of the content at the download or upload; it tells whether the copy on the PC was modified.</summary>
    public string? BaseHash { get; set; }

    /// <summary>
    /// Time of the last change of the working copy (Working, in the temporary mode on the NAS) right after the download
    /// or upload, read back from the folder – a faster check without the hash. The name comes from the reference.
    /// </summary>
    public DateTime? PcLastWriteUtc { get; set; }

    /// <summary>Size of the working copy right after the download or upload.</summary>
    public long? PcLength { get; set; }

    /// <summary>The same for the copy in the folder Current (new in M2, written from M3 on); null = not known.</summary>
    public DateTime? CurrentLastWriteUtc { get; set; }

    public long? CurrentLength { get; set; }

    public DateTime? LastDownloadUtc { get; set; }

    public DateTime? LastUploadUtc { get; set; }

    public string? LastArchivePath { get; set; }

    [JsonIgnore]
    public bool HasBase => BaseHash is not null && ServerLastWriteUtc is not null && ServerLength is not null;
}

/// <summary>
/// Baseline of one file in a managed folder (docs/rozbor_m3b.md, 4.1): the file on the server and on the PC (in the
/// temporary mode on the NAS) at the last download or upload, and the SHA-256 of its content then. After a download or
/// an upload both sides have the same size and time (the copy gets the time of its source).
/// </summary>
public sealed class FolderFileBaseline
{
    public DateTime? ServerLastWriteUtc { get; set; }

    public long? ServerLength { get; set; }

    public DateTime? PcLastWriteUtc { get; set; }

    public long? PcLength { get; set; }

    public string? Hash { get; set; }

    /// <summary>All values are known; an incomplete baseline (a hand-edited state.json) counts as none.</summary>
    [JsonIgnore]
    public bool IsComplete => ServerLastWriteUtc is not null && ServerLength is not null
        && PcLastWriteUtc is not null && PcLength is not null && !string.IsNullOrEmpty(Hash);
}

/// <summary>
/// State of one managed folder: the baselines of its files by the relative path (case does not matter, e.g.
/// "SKLEP\Nabídka 2026-040.pdf") and the times of the last download and upload for the column Last.
/// </summary>
public sealed class FolderSyncState
{
    public DateTime? LastDownloadUtc { get; set; }

    public DateTime? LastUploadUtc { get; set; }

    public Dictionary<string, FolderFileBaseline> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The baseline of the file, or null when it has none (or an incomplete one).</summary>
    public FolderFileBaseline? Find(string relativePath) =>
        Files.TryGetValue(relativePath, out var baseline) && baseline.IsComplete ? baseline : null;

    /// <summary>
    /// Makes a state read from state.json safe to use: no null entries, keys without case (System.Text.Json creates the
    /// dictionary with the default comparer; of two keys that differ only in case the first one stays).
    /// </summary>
    internal void Normalize()
    {
        var files = new Dictionary<string, FolderFileBaseline>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, baseline) in Files ?? [])
        {
            if (!string.IsNullOrWhiteSpace(path) && baseline is not null)
                files.TryAdd(path, baseline);
        }
        Files = files;
    }
}

/// <summary>
/// State of all files and the height of the log in the main window, saved in state.json (separately from the settings).
/// </summary>
public sealed class SyncStateData
{
    /// <summary>
    /// Version of the schema of state.json. Version 3 (M3b) adds the managed folders; a state of version 2 is converted
    /// (AppDataStore keeps a copy of it), that of version 1 (0.1.0) is set aside.
    /// </summary>
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>
    /// Height of the log the user set by the splitter in the main window (M3c); null or missing = not set, the default
    /// applies. It needs no new version of the schema: an older StorageFerry ignores it.
    /// </summary>
    public double? LogHeight { get; set; }

    /// <summary>State by the <see cref="TrackedFile.Id"/> of the file in the settings.</summary>
    public Dictionary<Guid, FileSyncState> Files { get; set; } = new();

    /// <summary>State of the managed folders by the <see cref="ManagedFolder.Id"/> in the settings.</summary>
    public Dictionary<Guid, FolderSyncState> Folders { get; set; } = new();

    /// <summary>
    /// State of the synchronization PC → NAS (M4, docs/rozbor_m4.md, 4). It is apart from the baselines: a download rewrites
    /// those and a changed path on the server drops them, which does not concern the copies on the NAS. It needs no new
    /// version of the schema: without it the copies on the NAS count as not synced yet, which is safe.
    /// </summary>
    public NasSyncState Nas { get; set; } = new();

    /// <summary>
    /// The versions of the application (docs/rozbor_m5.md, 5.1). It needs no new version of the schema: without it the next
    /// check is only repeated and the window What's new stays closed.
    /// </summary>
    public UpdateState Updates { get; set; } = new();

    /// <summary>State of the folder; an empty one is created when the folder has none yet.</summary>
    public FolderSyncState GetFolder(Guid folderId)
    {
        if (!Folders.TryGetValue(folderId, out var state))
        {
            state = new FolderSyncState();
            Folders[folderId] = state;
        }
        return state;
    }

    /// <summary>State of the folder, or null when it has none – nothing is added (the check only reads).</summary>
    public FolderSyncState? FindFolder(Guid folderId) => Folders.TryGetValue(folderId, out var state) ? state : null;

    /// <summary>State of the file; an empty one is created when the file has none yet.</summary>
    public FileSyncState Get(Guid fileId)
    {
        if (!Files.TryGetValue(fileId, out var state))
        {
            state = new FileSyncState();
            Files[fileId] = state;
        }
        return state;
    }

    /// <summary>State of the file, or null when it has none – unlike <see cref="Get"/>, nothing is added (the check only reads).</summary>
    public FileSyncState? Find(Guid fileId) => Files.TryGetValue(fileId, out var state) ? state : null;

    /// <summary>Removes the state of files and managed folders that are no longer in the settings (their Ids are not given).</summary>
    public void RemoveUnknown(IEnumerable<Guid> knownIds)
    {
        var known = knownIds.ToHashSet();
        foreach (var id in Files.Keys.Where(id => !known.Contains(id)).ToList())
            Files.Remove(id);
        foreach (var id in Folders.Keys.Where(id => !known.Contains(id)).ToList())
            Folders.Remove(id);
        Nas.RemoveUnknown(known);
    }

    /// <summary>The Ids of all files and managed folders of the settings, for <see cref="RemoveUnknown"/>.</summary>
    public static IEnumerable<Guid> KnownIds(AppSettings settings) =>
        settings.Groups.SelectMany(g => g.Files.Select(f => f.Id).Concat(g.ManagedFolders.Select(f => f.Id)));

    /// <summary>
    /// Makes a state read from a hand-edited state.json safe to use: no null list or entries and no height that is not a
    /// number (1e999 is read as infinity, which could not be written back).
    /// </summary>
    internal void Normalize()
    {
        if (LogHeight is { } height && !double.IsFinite(height))
            LogHeight = null;

        Files ??= new();
        foreach (var id in Files.Where(pair => pair.Value is null).Select(pair => pair.Key).ToList())
            Files.Remove(id);

        Folders ??= new();
        foreach (var id in Folders.Where(pair => pair.Value is null).Select(pair => pair.Key).ToList())
            Folders.Remove(id);
        foreach (var folder in Folders.Values)
            folder.Normalize();

        Nas ??= new();
        Nas.Normalize();
        Updates ??= new();
    }
}
