// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;

namespace StorageFerry.Core.Services;

/// <summary>A read that did not finish within its limit; its root is unavailable for the rest of the round.</summary>
internal sealed class NoAnswerException : Exception
{
}

/// <summary>
/// One round of reads – of the check (docs/rozbor_m2.md, 4) or of the synchronization to the NAS (docs/rozbor_m4.md, 9):
/// the roots and folders are checked once (each with its limit), each folder is listed once, every read has the read
/// limit, and a root that stops answering is unavailable for the rest of the round. It only reads.
/// </summary>
internal sealed class ReadRound(ReachabilityCache cache, ICheckReader reader, TimeSpan readTimeout)
{
    private readonly ConcurrentDictionary<string, Task<DirectoryState>> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<FolderListing>> _listings = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<FolderListing>> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<bool>> _links = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string Root, RootPlace Place), UnavailableRoot> _unavailable = new();

    /// <summary>
    /// Whether the root of the path answers – checked once per round; a root that stopped answering during a read
    /// of this place is unavailable for the rest of the round (by place: the server and the working folders never
    /// share a root, except in the tests).
    /// </summary>
    public async Task<bool> IsRootReachableAsync(string path, RootPlace place)
    {
        if (StoppedAnswering(path, place))
            return false;

        var reachable = await cache.IsRootReachableAsync(path).ConfigureAwait(false);
        if (!reachable && ReachabilityCache.RootOf(path) is { } root)
            _unavailable.TryAdd((root, place), new UnavailableRoot(root, place, StoppedAnswering: false));
        return reachable;
    }

    /// <summary>The root of the path stopped answering during this round (not at its start).</summary>
    public bool StoppedAnswering(string path, RootPlace place) =>
        ReachabilityCache.RootOf(path) is { } root && _unavailable.TryGetValue((root, place), out var found) && found.StoppedAnswering;

    /// <summary>The root of the path is unavailable for the rest of the round: a read or a write there got no answer.</summary>
    public void StopAnswering(string path, RootPlace place)
    {
        if (ReachabilityCache.RootOf(path) is { } root)
            _unavailable.TryAdd((root, place), new UnavailableRoot(root, place, StoppedAnswering: true));
    }

    public Task<DirectoryState> ProbeFolderAsync(string folder) => _folders.GetOrAdd(folder, cache.ProbeAsync);

    public Task<FolderListing> ListAsync(string folder, RootPlace place) =>
        _listings.GetOrAdd(folder, key => ReadAsync(key, place, () => reader.ListFolder(key)));

    /// <summary>Files and subfolders of a folder, listed once per round with the read limit (docs/rozbor_m3b.md, 4.2).</summary>
    public Task<FolderListing> ListDirectoryAsync(string folder, RootPlace place) =>
        _directories.GetOrAdd(folder, key => ReadAsync(key, place, () => reader.ListDirectory(key)));

    /// <summary>
    /// Whether a link is in place of the folder, asked once per round with the read limit (docs/rozbor_m4b.md, 3.1). A
    /// folder that cannot be looked at is not taken for a link here; right before a write the writers refuse it.
    /// </summary>
    public Task<bool> IsLinkAsync(string folder, RootPlace place) => _links.GetOrAdd(folder, key => LookAsync(key, place));

    private async Task<bool> LookAsync(string folder, RootPlace place)
    {
        try
        {
            return await ReadAsync(folder, place, () => reader.IsLink(folder)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public async Task<T> ReadAsync<T>(string path, RootPlace place, Func<T> read)
    {
        try
        {
            return await FileOps.WithTimeoutAsync(read, readTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            StopAnswering(path, place);
            throw new NoAnswerException();
        }
    }

    /// <summary>The finished listing of the files of a folder (<see cref="ListAsync"/>), or null when it was not listed in this round.</summary>
    public FolderListing? FinishedListing(string folder) =>
        _listings.TryGetValue(folder, out var listing) && listing.IsCompletedSuccessfully ? listing.Result : null;

    public IReadOnlyList<UnavailableRoot> UnavailableRoots() =>
        _unavailable.Values.OrderBy(root => root.Place).ThenBy(root => root.Root, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Old temporary files of the application in every folder listed in this round – also in the folders of the
    /// managed folders (docs/rozbor_m3b.md, 4.3) –, sorted by the folder.
    /// </summary>
    public IReadOnlyList<LeftoverFolder> LeftoverTemps(DateTime nowUtc) =>
        _listings.Concat(_directories)
            .Where(pair => pair.Value.IsCompletedSuccessfully)
            .DistinctBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new LeftoverFolder(pair.Key, pair.Value.Result.LeftoverTemps(nowUtc)))
            .Where(folder => folder.Files.Count > 0)
            .OrderBy(folder => folder.Folder, StringComparer.OrdinalIgnoreCase)
            .ToList();
}
