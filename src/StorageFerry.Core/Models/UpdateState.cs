// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Models;

/// <summary>
/// What the application remembers about its own versions in state.json. The record never changes, a new one takes its
/// place, so state.json may be saved from another thread meanwhile. The versions are texts such as 1.0.1: with another
/// text (a hand-edited file) the version is not known, the rest of the state stays.
/// </summary>
public sealed record UpdateState
{
    /// <summary>The last check for a new version that succeeded.</summary>
    public DateTime? LastCheckUtc { get; init; }

    /// <summary>
    /// The highest version this check found above the running one. It only shows the button Update to … after a restart on
    /// the same day; the list is read and verified again before anything is downloaded.
    /// </summary>
    public string? KnownVersion { get; init; }

    /// <summary>Written right before Update.exe starts: the next start finds out whether this version runs.</summary>
    public string? Installing { get; init; }

    /// <summary>The version that ran last; a higher one shows the window What's new.</summary>
    public string? LastRun { get; init; }
}
