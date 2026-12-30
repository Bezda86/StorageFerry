// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;

namespace StorageFerry.Core.Models;

/// <summary>How a synchronization to the NAS ended.</summary>
public enum NasSyncOutcome
{
    /// <summary>The temporary mode, or no group with a root folder on the NAS: nothing was read or written.</summary>
    NotUsed,

    /// <summary>A root folder on the NAS lies – or may lie – on the company server: nothing was written (CLAUDE.md, rule 5).</summary>
    NotStarted,

    /// <summary>A NAS did not answer, at the start or during the synchronization: the next one copies the rest.</summary>
    NasUnavailable,

    /// <summary>Every NAS answered until the end; single copies may have been skipped.</summary>
    Finished,
}

/// <summary>Result of a synchronization to the NAS for the window; the log has the details (docs/rozbor_m4.md, 10).</summary>
public sealed class NasSyncResult
{
    public required NasSyncOutcome Outcome { get; init; }

    /// <summary>The files copied, skipped and failed.</summary>
    public OperationSummary Summary { get; init; } = new();

    /// <summary>The NAS that did not answer.</summary>
    public IReadOnlyList<UnavailableRoot> UnavailableRoots { get; init; } = [];

    /// <summary>Old temporary files of the application in the compared folders on the PC and on the NAS; they stay, the log reports them.</summary>
    public IReadOnlyList<LeftoverFolder> LeftoverTemps { get; init; } = [];
}
