// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;

namespace StorageFerry.Core.Services;

/// <summary>Whether a folder exists, as far as can be found out within the time limit.</summary>
public enum DirectoryState
{
    /// <summary>The folder is there.</summary>
    Exists,

    /// <summary>The root of the path (disk, \\server\share) answered, but the folder is not there.</summary>
    Missing,

    /// <summary>The root of the path or the folder did not answer within the time limit (no VPN, NAS off, drive not connected).</summary>
    Unavailable,
}

/// <summary>Finds out whether folders exist without blocking the caller (CLAUDE.md, rule 6). The tests use a fake.</summary>
public interface IDirectoryProbe
{
    Task<DirectoryState> ProbeAsync(string directory);
}

/// <summary>
/// One round of checks of folders (reference: ReachabilityCache): the root of each path – the disk or the shared folder
/// \\server\share – is checked first and only once, so without VPN the round waits once for the time limit, not once for
/// every folder. Checks may run in parallel; they share the check of their root. Nothing is created.
/// </summary>
public sealed class ReachabilityCache : IDirectoryProbe
{
    /// <summary>Time limit of one check; a local disk answers in milliseconds, a server without VPN would hang for tens of seconds.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, Lazy<Task<bool>>> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, bool> _exists;

    public ReachabilityCache(TimeSpan timeout)
        : this(timeout, Directory.Exists)
    {
    }

    /// <summary>With the check given by the caller, so the tests can simulate paths that hang or count the checks.</summary>
    internal ReachabilityCache(TimeSpan timeout, Func<string, bool> exists)
    {
        Timeout = timeout;
        _exists = exists;
    }

    public TimeSpan Timeout { get; }

    /// <summary>Whether the root of the path answers within the limit; each root is checked once per instance.</summary>
    public Task<bool> IsRootReachableAsync(string path)
    {
        var root = RootOf(path);
        return root is null
            ? Task.FromResult(false)
            : _roots.GetOrAdd(root, key => new Lazy<Task<bool>>(() => FileOps.DirectoryExistsAsync(key, Timeout, _exists))).Value;
    }

    /// <summary>Exists, missing (the root answered) or unavailable (the root or the folder did not answer in time).</summary>
    public async Task<DirectoryState> ProbeAsync(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var root = RootOf(directory);
        if (root is null)
            return await FileOps.ProbeDirectoryAsync(directory, Timeout, _exists).ConfigureAwait(false);

        if (!await IsRootReachableAsync(directory).ConfigureAwait(false))
            return DirectoryState.Unavailable;

        return IsSamePath(directory, root)
            ? DirectoryState.Exists
            : await FileOps.ProbeDirectoryAsync(directory, Timeout, _exists).ConfigureAwait(false);
    }

    /// <summary>The disk ("D:\") or the shared folder ("\\server\share") of a full path; null when it cannot be found.</summary>
    public static string? RootOf(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path.Trim()));
            return string.IsNullOrEmpty(root) ? null : root;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsSamePath(string path, string root) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())),
            Path.TrimEndingDirectorySeparator(root),
            StringComparison.OrdinalIgnoreCase);
}
