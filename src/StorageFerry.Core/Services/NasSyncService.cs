// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Services;

/// <summary>What the synchronization to the NAS is doing, for the bottom bar.</summary>
public enum NasSyncPhase
{
    /// <summary>Comparing the PC with the NAS; nothing is written.</summary>
    Comparing,

    /// <summary>Copying to the NAS.</summary>
    Copying,
}

/// <summary>
/// Progress of the synchronization to the NAS (docs/rozbor_m4.md, 3.2): the number of the item from 1 and their count –
/// of the managed files and folders, or of the files of the managed folder that is being copied.
/// </summary>
public readonly record struct NasSyncProgress(NasSyncPhase Phase, int Number, int Count, string? Folder = null);

/// <summary>
/// Synchronization PC → NAS (docs/rozbor_m4.md, 3; reference: NasSyncService): the copies of the managed files in Working
/// and Current, the backups the NAS does not have and the managed folders. It always compares everything, so whatever
/// could not be copied is copied by the next one. The files on the PC are only read and the company server is never
/// touched. In the temporary mode the service itself refuses to run (CLAUDE.md, rule 5).
/// </summary>
public sealed partial class NasSyncService
{
    /// <summary>How long a root or a folder may take to answer (CLAUDE.md, rule 6).</summary>
    public TimeSpan ProbeTimeout { get; init; } = ReachabilityCache.DefaultTimeout;

    /// <summary>How long the listing of one folder and the reads right before a write may take.</summary>
    public TimeSpan ReadTimeout { get; init; } = ServerSyncService.DefaultReadTimeout;

    /// <summary>A copy or a read for the SHA-256 that transfers no block for this long is stopped.</summary>
    public TimeSpan NoProgressTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The listings of the folders; the tests give one that hangs or counts.</summary>
    public ICheckReader Reader { get; init; } = new FileSystemCheckReader();

    /// <summary>A new round of checks of roots and folders; the tests give one with paths that hang.</summary>
    internal Func<TimeSpan, ReachabilityCache> NewRound { get; init; } = timeout => new ReachabilityCache(timeout);

    /// <summary>Reads right before a write: facts through an open handle, locks by name (docs/rozbor_m4.md, 5.2).</summary>
    public IFreshReader FreshReader { get; init; } = new FileSystemFreshReader();

    /// <summary>Attempts of a rename onto a copy held open by another program, and the pause between them.</summary>
    public int RenameAttempts { get; init; } = 3;

    public TimeSpan RenamePause { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The clock for the time of the synchronization and the batches of the saves.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The tests step in at the points of the synchronization (an error, another program); null in the application.</summary>
    internal Action<OperationPoint, string>? Checkpoint { get; init; }

    /// <summary>What the log in the window has already shown while the application runs; the application has one service.</summary>
    private readonly NasLogMemory _shown = new();

    /// <summary>
    /// After an error on a path: whether its root still answers (a new check with the probe limit). When it does not, it is
    /// unavailable for the rest of the round and <see cref="NoAnswerException"/> ends the work there.
    /// </summary>
    private async Task EnsureAnswersAsync(string path, RootPlace place, ReadRound round)
    {
        if (await NewRound(ProbeTimeout).IsRootReachableAsync(path).ConfigureAwait(false))
            return;

        round.StopAnswering(path, place);
        throw new NoAnswerException();
    }
}
