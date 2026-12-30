// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.Json.Serialization;
using StorageFerry.Core.Services;

namespace StorageFerry.Core.Models;

/// <summary>
/// How the application last left one copy on the NAS (docs/rozbor_m4.md, 4): the time of the last change and the size read
/// from the NAS, and the SHA-256 of what was copied there. A copy that matches it was changed by nobody since.
/// </summary>
public class NasCopyFacts
{
    public DateTime? LastWriteUtc { get; set; }

    public long? Length { get; set; }

    /// <summary>SHA-256 of the copied content; null for an adopted copy – the same as on the PC, its content was not read.</summary>
    public string? Hash { get; set; }

    /// <summary>The time and the size are known; an incomplete record (a hand-edited state.json) counts as none.</summary>
    [JsonIgnore]
    public bool IsComplete => LastWriteUtc is not null && Length is not null;

    /// <summary>The copy has the size and the time (within 2 s) the application left it with.</summary>
    public bool Matches(FileFacts copy) =>
        copy.Exists && copy.Length == Length && LastWriteUtc is { } time && FileOps.TimesEqual(time, copy.LastWriteTimeUtc);

    /// <summary>The record of an adopted copy: the same as on the PC, nothing was copied and its content was not read.</summary>
    internal static NasCopyFacts Adopted(FileFacts copy) => new() { LastWriteUtc = copy.LastWriteTimeUtc, Length = copy.Length };
}

/// <summary>
/// The copy of a managed file in Working or Current on the NAS. The state belongs to the path: with another root folder on
/// the NAS or another name of the folder there is no state, so a copy is never compared with another place.
/// </summary>
public sealed class NasCopyState : NasCopyFacts
{
    public string? Path { get; set; }

    internal static NasCopyState At(string path, NasCopyFacts facts) =>
        new() { Path = path, LastWriteUtc = facts.LastWriteUtc, Length = facts.Length, Hash = facts.Hash };
}

/// <summary>The copies of one managed file on the NAS.</summary>
public sealed class NasFileState
{
    public NasCopyState? Working { get; set; }

    public NasCopyState? Current { get; set; }
}

/// <summary>The copies of the files of one managed folder on the NAS by the relative path (case does not matter).</summary>
public sealed class NasFolderState
{
    /// <summary>The managed folder on the NAS the records belong to.</summary>
    public string? Path { get; set; }

    public Dictionary<string, NasCopyFacts> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The record of the file, or null when it has none (or an incomplete one).</summary>
    public NasCopyFacts? Find(string relativePath) =>
        Files.TryGetValue(relativePath, out var facts) && facts.IsComplete ? facts : null;

    /// <summary>No null entries and keys without case (as <see cref="FolderSyncState.Normalize"/>).</summary>
    internal void Normalize()
    {
        var files = new Dictionary<string, NasCopyFacts>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, facts) in Files ?? [])
        {
            if (!string.IsNullOrWhiteSpace(path) && facts is not null)
                files.TryAdd(path, facts);
        }
        Files = files;
    }
}

/// <summary>
/// State of the synchronization PC → NAS, the section Nas of state.json (docs/rozbor_m4.md, 4): the last finished
/// synchronization and what it could not copy, for the block PC and NAS, and how the application left each copy on the NAS.
/// A missing section – also after a damaged state.json or an older version – means no state, which is safe: the same copies
/// are adopted, different ones go through the safety net (CLAUDE.md, rule 5).
/// </summary>
public sealed class NasSyncState
{
    /// <summary>End of the last finished synchronization: the NAS answered until its end; single copies may have been skipped.</summary>
    public DateTime? LastSyncUtc { get; set; }

    /// <summary>How many files (and groups skipped as a whole) the last finished synchronization did not copy.</summary>
    public int NotCopied { get; set; }

    /// <summary>Since when the NAS does not answer; null after a finished synchronization.</summary>
    public DateTime? UnavailableSinceUtc { get; set; }

    /// <summary>The copies of the managed files by the <see cref="TrackedFile.Id"/>.</summary>
    public Dictionary<Guid, NasFileState> Files { get; set; } = new();

    /// <summary>The copies of the managed folders by the <see cref="ManagedFolder.Id"/>.</summary>
    public Dictionary<Guid, NasFolderState> Folders { get; set; } = new();

    /// <summary>The state of the copy of a managed file in Working or Current on this path of the NAS, or null.</summary>
    public NasCopyState? Find(Guid fileId, FolderKind kind, string path)
    {
        if (!Files.TryGetValue(fileId, out var file))
            return null;

        var copy = kind == FolderKind.Working ? file.Working : file.Current;
        return copy is { IsComplete: true } && SamePath(copy.Path, path) ? copy : null;
    }

    /// <summary>Records how the application left the copy of a managed file in Working or Current.</summary>
    public void Record(Guid fileId, FolderKind kind, string path, NasCopyFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!Files.TryGetValue(fileId, out var file))
            Files[fileId] = file = new NasFileState();

        if (kind == FolderKind.Working)
            file.Working = NasCopyState.At(path, facts);
        else if (kind == FolderKind.Current)
            file.Current = NasCopyState.At(path, facts);
        else
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only the copies in Working and Current have a state.");
    }

    /// <summary>The records of a managed folder on this path of the NAS, or null – nothing is added.</summary>
    public NasFolderState? FindFolder(Guid folderId, string path) =>
        Folders.TryGetValue(folderId, out var folder) && SamePath(folder.Path, path) ? folder : null;

    /// <summary>The records of a managed folder on this path of the NAS; records of another path are dropped.</summary>
    public NasFolderState GetFolder(Guid folderId, string path)
    {
        if (FindFolder(folderId, path) is { } found)
            return found;

        var folder = new NasFolderState { Path = path };
        Folders[folderId] = folder;
        return folder;
    }

    /// <summary>Removes the state of files and managed folders that are no longer in the settings.</summary>
    internal void RemoveUnknown(IReadOnlySet<Guid> knownIds)
    {
        foreach (var id in Files.Keys.Where(id => !knownIds.Contains(id)).ToList())
            Files.Remove(id);
        foreach (var id in Folders.Keys.Where(id => !knownIds.Contains(id)).ToList())
            Folders.Remove(id);
    }

    /// <summary>Makes a state read from a hand-edited state.json safe to use: no null lists or entries.</summary>
    internal void Normalize()
    {
        NotCopied = Math.Max(0, NotCopied);
        Files ??= new();
        foreach (var id in Files.Where(pair => pair.Value is null).Select(pair => pair.Key).ToList())
            Files.Remove(id);

        Folders ??= new();
        foreach (var id in Folders.Where(pair => pair.Value is null).Select(pair => pair.Key).ToList())
            Folders.Remove(id);
        foreach (var folder in Folders.Values)
            folder.Normalize();
    }

    private static bool SamePath(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
