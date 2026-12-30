// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>A folder on the PC whose saves start the automatic synchronization.</summary>
/// <param name="Path">Full path of the folder.</param>
/// <param name="FileNames">The files that count, directly in the folder; null for a managed folder, where every file counts, also in its subfolders.</param>
public sealed record WatchedFolder(string Path, IReadOnlySet<string>? FileNames);

/// <summary>A folder whose saves cannot be watched, and why.</summary>
public sealed record WatchFailure(string Folder, string Reason);

/// <summary>
/// When the next automatic synchronization starts (docs/rozbor_m4.md, 3.4; reference: ChangeWatcher): some minutes after
/// the last save of a managed file in Working or of a file in a managed folder on the PC; the window sets the time also
/// after the start and when the NAS did not answer. It only watches and measures the time – the synchronization starts
/// the one who listens to <see cref="Elapsed"/>. The events come from other threads than the one of the window.
/// </summary>
public sealed class ChangeWatcher : IDisposable
{
    /// <summary>Saves closer together do not move the time again: a program raises several events for one save.</summary>
    private static readonly TimeSpan SameSave = TimeSpan.FromSeconds(1);

    /// <summary>A folder that fails again sooner than this after its watching was renewed is given up.</summary>
    private static readonly TimeSpan RenewAgainAfter = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _clock;
    private readonly Lock _sync = new();
    private List<Watched> _watched = [];
    private TimeSpan _delay = Timeout.InfiniteTimeSpan;
    private DateTimeOffset? _next;
    private ITimer? _timer;
    private long _saves;
    private bool _disposed;

    /// <param name="clock">The clock of the timer; the tests give one that they move.</param>
    public ChangeWatcher(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    /// <summary>The time has come: the automatic synchronization should start.</summary>
    public event EventHandler? Elapsed;

    /// <summary><see cref="Next"/> changed.</summary>
    public event EventHandler? NextChanged;

    /// <summary>The watching of a folder broke and could not be renewed.</summary>
    public event EventHandler<WatchFailure>? Failed;

    /// <summary>The watcher of one folder; the tests give one whose events they raise.</summary>
    internal Func<string, FileSystemWatcher> NewWatcher { get; init; } = folder => new FileSystemWatcher(folder);

    /// <summary>When the next automatic synchronization starts; null when nothing waits for it.</summary>
    public DateTimeOffset? Next
    {
        get
        {
            lock (_sync)
                return _next;
        }
    }

    /// <summary>How many saves have come; a synchronization remembers it at its start for <see cref="CancelUnlessSavedSince"/>.</summary>
    public long Saves
    {
        get
        {
            lock (_sync)
                return _saves;
        }
    }

    /// <summary>The folders that are watched now.</summary>
    internal IReadOnlyList<string> WatchedFolders
    {
        get
        {
            lock (_sync)
                return _watched.ConvertAll(watched => watched.Folder.Path);
        }
    }

    /// <summary>
    /// What is watched: in every group with a root folder on the NAS the active files in Working on the PC and the managed
    /// folders. Nothing in the temporary mode (CLAUDE.md, rule 5).
    /// </summary>
    public static IReadOnlyList<WatchedFolder> FoldersOf(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var folders = new List<WatchedFolder>();
        foreach (var group in NasGroup.Of(settings).Where(group => group.HasValidPaths))
        {
            var names = group.ActiveFiles.Select(file => file.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (names.Count > 0)
                folders.Add(new WatchedFolder(group.FolderOf(FolderPlace.Pc, FolderKind.Working), names));
            folders.AddRange(group.Group.ManagedFolders.Select(folder => group.ManagedFolder(FolderPlace.Pc, folder)).OfType<string>().Select(path => new WatchedFolder(path, null)));
        }
        return folders;
    }

    /// <summary>
    /// Watches the folders from now on, the delay is the time from a save to the synchronization. A folder that does not
    /// exist yet is left out; the next call finds it. Everything is watched anew each time: the watcher of a folder that
    /// was renamed goes on with the renamed one without any error and would not see the new one at its path. The old
    /// watchers end only after the new ones have started, so no save is missed. The disk is never read with the lock held,
    /// so the window does not wait for it. Returns the folders that cannot be watched.
    /// </summary>
    public IReadOnlyList<WatchFailure> Watch(IEnumerable<WatchedFolder> folders, TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(folders);

        var started = new List<Watched>();
        var failures = new List<WatchFailure>();
        foreach (var folder in folders)
        {
            var (watched, reason) = Start(folder);
            if (watched is not null)
                started.Add(watched);
            if (reason is not null)
                failures.Add(new WatchFailure(folder.Path, reason));
        }

        List<Watched> ended;
        lock (_sync)
        {
            ended = started.Where(watched => _disposed || watched.Error is not null).ToList();
            started.RemoveAll(ended.Contains);
            ended.AddRange(_watched);
            _watched = started;
            _delay = delay;
        }
        ended.ForEach(watched => watched.Dispose());
        return failures;
    }

    /// <summary>Nothing is watched and nothing waits any more (the automatic synchronization is off, the temporary mode).</summary>
    public void Stop()
    {
        List<Watched> ended;
        lock (_sync)
        {
            ended = _watched;
            _watched = [];
        }
        ended.ForEach(watched => watched.Dispose());
        Cancel();
    }

    /// <summary>The next synchronization starts after this time, whatever was set before.</summary>
    public void Schedule(TimeSpan after)
    {
        lock (_sync)
            SetTimer(after);
        NextChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// A synchronization finished that started when <see cref="Saves"/> was <paramref name="saves"/>: nothing waits any
    /// more, unless something was saved since (docs/rozbor_m4.md, 3.4 step 7).
    /// </summary>
    public void CancelUnlessSavedSince(long saves)
    {
        lock (_sync)
        {
            if (_saves != saves)
                return;
        }
        Cancel();
    }

    public void Dispose()
    {
        lock (_sync)
            _disposed = true;
        Stop();
    }

    private void Cancel()
    {
        lock (_sync)
        {
            if (_next is null)
                return;
            SetTimer(null);
        }
        NextChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sets or cancels the timer; with the lock held. Each time is a new timer, so one that is already firing is recognized.</summary>
    private void SetTimer(TimeSpan? after)
    {
        _timer?.Dispose();
        _timer = null;
        _next = null;
        if (after is not { } time || _disposed)
            return;

        _next = _clock.GetUtcNow() + time;
        var token = new TimerToken();
        _timer = token.Timer = _clock.CreateTimer(_ => OnTimer(token), null, time, Timeout.InfiniteTimeSpan);
    }

    private void OnTimer(TimerToken token)
    {
        lock (_sync)
        {
            if (_timer is null || !ReferenceEquals(_timer, token.Timer))
                return;
            SetTimer(null);
        }
        NextChanged?.Invoke(this, EventArgs.Empty);
        Elapsed?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ Saves

    /// <summary>The watcher of a folder; neither a watcher nor a reason when the folder does not exist.</summary>
    private (Watched? Watched, string? Reason) Start(WatchedFolder folder)
    {
        Watched? watched = null;
        try
        {
            if (!Directory.Exists(folder.Path))
                return (null, null);

            watched = new Watched(folder, NewWatcher(folder.Path));
            var watcher = watched.Watcher;
            watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
            if (folder.FileNames is null)
            {
                // A whole folder moved in raises an event only for itself, not for its files.
                watcher.NotifyFilter |= NotifyFilters.DirectoryName;
                watcher.IncludeSubdirectories = true;
            }
            var started = watched;
            watcher.Changed += (_, e) => OnEvent(started, e);
            watcher.Created += (_, e) => OnEvent(started, e);
            watcher.Renamed += (_, e) => OnEvent(started, e);
            watcher.Error += (_, e) => OnError(started, e.GetException());
            watcher.EnableRaisingEvents = true;

            // Windows may refuse the watching right away; the error comes as an event, before the watcher is in use.
            if (watched.Error is { } error)
            {
                watched.Dispose();
                return (null, error.Message);
            }
            return (watched, null);
        }
        catch (Exception ex)
        {
            // Whatever the reason, the folder is not watched; Sync now and the synchronization after an operation still work.
            watched?.Dispose();
            return (null, ex.Message);
        }
    }

    /// <summary>LibreOffice and Excel save over a temporary file and a rename, other programs directly: both count.</summary>
    private void OnEvent(Watched watched, FileSystemEventArgs e)
    {
        if (Counts(watched.Folder, e))
            Saved(watched);
    }

    private void Saved(Watched watched)
    {
        lock (_sync)
        {
            if (!_watched.Contains(watched))
                return;

            _saves++;
            var next = _clock.GetUtcNow() + _delay;
            if (_next is { } waiting && next >= waiting && next - waiting < SameSave)
                return;
            SetTimer(_delay);
        }
        NextChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Windows lost some events or stopped watching the folder (a disconnected disk, a deleted folder): something may have
    /// been saved, so it counts as a save. After lost events the watcher goes on by itself, otherwise it starts anew.
    /// </summary>
    private void OnError(Watched watched, Exception error)
    {
        lock (_sync)
        {
            if (!_watched.Contains(watched))
            {
                // Not in use yet, or not any more.
                watched.Error ??= error;
                return;
            }
        }

        if (error is InternalBufferOverflowException)
        {
            Saved(watched);
            return;
        }

        var now = _clock.GetUtcNow();
        var (renewed, reason) = watched.RenewedAt is { } last && now - last < RenewAgainAfter ? (null, error.Message) : Start(watched.Folder);
        if (renewed is not null)
            renewed.RenewedAt = now;

        Saved(watched);
        lock (_sync)
        {
            var index = _watched.IndexOf(watched);
            if (index >= 0 && renewed is { Error: null })
            {
                _watched[index] = renewed;
                renewed = null;
            }
            else if (index >= 0)
            {
                _watched.RemoveAt(index);
            }
            else
            {
                // Watched anew by the window meanwhile, or not watched any more.
                reason = null;
            }
        }
        renewed?.Dispose();
        watched.Dispose();
        if (reason is not null)
            Failed?.Invoke(this, new WatchFailure(watched.Folder.Path, reason));
    }

    /// <summary>
    /// The event is a save of something the synchronization copies: an active file in Working, or a file of a managed
    /// folder that is not left out (<see cref="FolderTreeFilter"/>, <see cref="TransferRules"/>) – a program writing a hidden
    /// or a temporary file again and again would put the synchronization off for ever.
    /// </summary>
    private static bool Counts(WatchedFolder folder, FileSystemEventArgs e)
    {
        if (folder.FileNames is not null)
            return folder.FileNames.Contains(Path.GetFileName(e.FullPath));

        try
        {
            var path = folder.Path;
            var relative = Path.GetRelativePath(folder.Path, e.FullPath);
            var parts = relative.Split(Path.DirectorySeparatorChar);
            foreach (var parent in parts[..^1])
            {
                path = Path.Combine(path, parent);
                if (FolderTreeFilter.SkipsFolder(Entry(path, parent)))
                    return false;
            }

            var item = Entry(e.FullPath, parts[^1]);
            if ((item.Attributes & FileAttributes.Directory) == 0)
                return !FolderTreeFilter.SkipsFile(item) && !TransferRules.IsBlocked(relative);

            // A folder changes with every file in it, also with a lock; only a new or a renamed one brings files with it.
            return e.ChangeType != WatcherChangeTypes.Changed && !FolderTreeFilter.SkipsFolder(item) && !TransferRules.IsFolderBlocked(relative);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Gone meanwhile (a temporary file): there is nothing to copy.
            return false;
        }
        catch (Exception)
        {
            // It cannot be told: better one synchronization more than a save that is never copied.
            return true;
        }
    }

    private static FolderEntry Entry(string path, string name) => new(name, 0, default, File.GetAttributes(path));

    private sealed class TimerToken
    {
        public ITimer? Timer { get; set; }
    }

    private sealed class Watched(WatchedFolder folder, FileSystemWatcher watcher) : IDisposable
    {
        public WatchedFolder Folder { get; } = folder;

        public FileSystemWatcher Watcher { get; } = watcher;

        /// <summary>The error that ended the watching before the watcher was in use.</summary>
        public Exception? Error { get; set; }

        /// <summary>When the watching was started anew after an error; null when it was not.</summary>
        public DateTimeOffset? RenewedAt { get; set; }

        public void Dispose() => Watcher.Dispose();
    }
}
