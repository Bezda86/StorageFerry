// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>What the synchronization PC → NAS does with one copy (docs/rozbor_m4.md, 5.1 and 6.1).</summary>
public enum NasDecision
{
    /// <summary>Not on the PC: nothing is copied and a copy on the NAS stays (the NAS is never read back).</summary>
    NotOnPc,

    /// <summary>Not on the NAS yet: copied, never over a file that appeared meanwhile.</summary>
    New,

    /// <summary>The same on both sides and the state knows it: nothing to do.</summary>
    Unchanged,

    /// <summary>The same on both sides without a (matching) state: only the state is saved, nothing is copied.</summary>
    Adopt,

    /// <summary>The copy on the NAS is as the application left it and the one on the PC changed: overwritten without a backup.</summary>
    Overwrite,

    /// <summary>
    /// The copy on the NAS is not as the application left it, but its content is the same as on the PC or as at the last
    /// synchronization – only the time differs: overwritten without a backup, nothing is lost.
    /// </summary>
    SameContent,

    /// <summary>
    /// Something else changed the copy on the NAS (or the application has not synced it yet and it is different): of a
    /// managed file it is saved to Backup on the NAS first, in a managed folder it is not overwritten (CLAUDE.md, rule 5).
    /// </summary>
    ChangedElsewhere,

    /// <summary>The size and the time do not settle it: the SHA-256 of the copy on the NAS is needed (<see cref="NasComparer.ByContent"/>).</summary>
    CompareContent,
}

/// <summary>
/// Pure decisions about one copy on the NAS without any read (docs/rozbor_m4.md, 5.1 and 6.1), the same for the copies in
/// Working and Current and for the files of the managed folders. The size and the time (within 2 s) come first; the
/// SHA-256 is needed only when the copy on the NAS differs both from the PC and from the state but may still have a
/// content that is known.
/// </summary>
public static class NasComparer
{
    /// <summary>The copies are the same: the same size and time of the last change within 2 s.</summary>
    public static bool Same(FileFacts pc, FileFacts nas) =>
        pc.Exists && nas.Exists && pc.Length == nas.Length && FileOps.TimesEqual(pc.LastWriteTimeUtc, nas.LastWriteTimeUtc);

    /// <summary>The decision from the size and the time of both copies and the state of the copy on the NAS (null = none).</summary>
    public static NasDecision ByFacts(FileFacts pc, FileFacts nas, NasCopyFacts? state)
    {
        if (!pc.Exists)
            return NasDecision.NotOnPc;
        if (!nas.Exists)
            return NasDecision.New;

        var asLeft = state?.Matches(nas) == true;
        if (Same(pc, nas))
            return asLeft ? NasDecision.Unchanged : NasDecision.Adopt;
        if (asLeft)
            return NasDecision.Overwrite;

        return NeedsPcHash(pc, nas) || MayEqualState(nas, state) ? NasDecision.CompareContent : NasDecision.ChangedElsewhere;
    }

    /// <summary>The content of the copy on the PC has to be compared too: only copies of the same size can have the same content.</summary>
    public static bool NeedsPcHash(FileFacts pc, FileFacts nas) => pc.Exists && nas.Exists && pc.Length == nas.Length;

    /// <summary>
    /// The decision after <see cref="NasDecision.CompareContent"/>: the SHA-256 of the copy on the NAS against the one on the
    /// PC (null when <see cref="NeedsPcHash"/> says it is not needed) and against the last synchronization.
    /// </summary>
    public static NasDecision ByContent(string nasHash, string? pcHash, NasCopyFacts? state)
    {
        ArgumentException.ThrowIfNullOrEmpty(nasHash);
        return SameHash(nasHash, pcHash) || SameHash(nasHash, state?.Hash) ? NasDecision.SameContent : NasDecision.ChangedElsewhere;
    }

    private static bool MayEqualState(FileFacts nas, NasCopyFacts? state) => !string.IsNullOrEmpty(state?.Hash) && state.Length == nas.Length;

    private static bool SameHash(string hash, string? other) => string.Equals(hash, other, StringComparison.OrdinalIgnoreCase);
}
