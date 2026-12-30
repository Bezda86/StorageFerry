// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core;

/// <summary>
/// Lock that lets only one instance of the application work: a named mutex of the Windows session. Two instances would
/// watch and synchronize the same files and overwrite each other's state.
/// </summary>
public sealed class SingleInstanceLock : IDisposable
{
    private readonly Mutex _mutex;
    private bool _owned = true;

    private SingleInstanceLock(Mutex mutex)
    {
        _mutex = mutex;
    }

    /// <summary>
    /// Takes the lock, waiting at most the given time: zero for a normal start, longer for a restart, whose old
    /// instance is still ending. A lock left by an instance that crashed counts as free. Returns null when another
    /// instance holds the lock.
    /// </summary>
    public static SingleInstanceLock? TryAcquire(string name, TimeSpan wait)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var mutex = new Mutex(initiallyOwned: false, name);
        bool owned;
        try
        {
            owned = mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            // The previous holder ended without releasing the lock; Windows hands it over to this instance.
            owned = true;
        }

        if (owned)
            return new SingleInstanceLock(mutex);

        mutex.Dispose();
        return null;
    }

    /// <summary>Releases the lock. It must be called on the thread that took it (the thread of the windows).</summary>
    public void Dispose()
    {
        if (_owned)
        {
            _owned = false;
            _mutex.ReleaseMutex();
        }
        _mutex.Dispose();
    }
}
