// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace StorageFerry.Core.Services;

/// <summary>
/// What the check read from files while the application runs, each value with the size and the time of the file it was
/// read from (docs/rozbor_m3.md, 22.4): while the file has the same size and time, it is not read again. Holds the
/// content of the lock files (who has a document open, variant A) and the Subject of the documents. Nothing is saved.
/// </summary>
internal sealed class ReadMemory<T>
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The value read from the file when it had exactly this size and time of the last change.</summary>
    public bool TryGet(string path, long length, DateTime lastWriteTimeUtc, [MaybeNullWhen(false)] out T value)
    {
        if (_entries.TryGetValue(Key(path), out var entry) && entry.Length == length && entry.LastWriteTimeUtc == lastWriteTimeUtc)
        {
            value = entry.Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Remembers the value read from the file of this size and time; an older value of the path is forgotten.</summary>
    public void Remember(string path, long length, DateTime lastWriteTimeUtc, T value) =>
        _entries[Key(path)] = new Entry(length, lastWriteTimeUtc, value);

    /// <summary>The check finds a lock in the listing of its folder, the check before a write by the path of the document: one key for both.</summary>
    private static string Key(string path) => Path.GetFullPath(path);

    private sealed record Entry(long Length, DateTime LastWriteTimeUtc, T Value);
}
