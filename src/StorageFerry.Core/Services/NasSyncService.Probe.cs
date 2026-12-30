// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>
/// The question whether the NAS answers, before an automatic synchronization (docs/rozbor_m4.md, 3.4 step 3). It is asked
/// outside of an operation, so the buttons stay active while the disks of the NAS are starting.
/// </summary>
public sealed partial class NasSyncService
{
    /// <summary>
    /// Whether at least one NAS of the settings answers within <see cref="ProbeTimeout"/>. True also when no root folder
    /// on the NAS is valid: the synchronization itself says what is wrong.
    /// </summary>
    public async Task<bool> AnyNasAnswersAsync(AppSettings settings)
    {
        var roots = RootsOf(settings);
        if (roots.Count == 0)
            return true;

        var round = NewRound(ProbeTimeout);
        var answers = await Task.WhenAll(roots.Select(round.IsRootReachableAsync)).ConfigureAwait(false);
        return answers.Contains(true);
    }

    /// <summary>
    /// No NAS answered before an automatic synchronization, so it did not start: the log says it – in the window once,
    /// until the NAS answers again – and the state keeps since when. The caller saves the state; like a synchronization
    /// it may only run as the one operation (CLAUDE.md, rule 7).
    /// </summary>
    public void ReportUnavailable(AppSettings settings, SyncStateData state, AppLog log)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(log);

        state.Nas.UnavailableSinceUtc ??= Clock.GetUtcNow().UtcDateTime;
        new NasReport(log, NasSyncTrigger.Automatic, _shown).Finish(
            RootsOf(settings).Select(root => new UnavailableRoot(root, RootPlace.Nas, StoppedAnswering: false)).ToList(), [], ProbeTimeout);
    }

    private static List<string> RootsOf(AppSettings settings) =>
        NasGroup.Of(settings)
            .Where(group => group.HasValidPaths)
            .Select(group => ReachabilityCache.RootOf(group.NasRoot))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
