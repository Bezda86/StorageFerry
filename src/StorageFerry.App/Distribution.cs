// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Updates;
using StorageFerry.Localization;

namespace StorageFerry.App;

/// <summary>
/// The name of the application for Windows and Velopack, and where its new versions come from. The trial build of
/// tools/vydani.ps1 -Zkouska has Distribution.Trial.cs instead of this file; no other build has anything of the trial
/// (CLAUDE.md, rule 14; docs/rozbor_m5.md, 9.1).
/// </summary>
internal static class Distribution
{
    /// <summary>Name of the package and of its folder, of the folder in %APPDATA% and of the lock of the single instance.</summary>
    public const string Name = "StorageFerry";

    /// <summary>The keys of the author that sign the releases.</summary>
    public static IReadOnlyList<string> PublicKeys => ReleaseKeys.All;

    public static IReleaseSource Source => new GitHubReleases();

    /// <summary>The changes between two versions for the window What's new.</summary>
    public static Func<Version, Version, IReadOnlyList<VersionNews>> NewsSince => WhatsNew.Since;
}
