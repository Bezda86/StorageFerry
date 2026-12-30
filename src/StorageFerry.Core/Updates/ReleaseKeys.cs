// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Updates;

/// <summary>
/// The public parts of the two keys of the author that sign the list of releases (docs/rozbor_m5.md, 3.2). A new version is
/// taken only from a list signed by one of them. An installed application knows the keys it was built with, so a new key
/// comes in a release that one of these two signs. Without both of them the application does not look for new versions and
/// calls nothing on the internet, and the release script refuses a real release.
/// </summary>
public static class ReleaseKeys
{
    /// <summary>Signs every release; the private part is under a password on the computer of the author.</summary>
    public const string Main = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEx2x0a2EuFQ5G+IiMfh+1kniyRtOYjTe1MhbsVmreubaXQ9YtFobCZk0cSHY2hf9mnDTwTHpR6Ygk8idKzhnr9Q==";

    /// <summary>Signs the next release when the main key is lost or leaked; the private part is only on a flash drive elsewhere.</summary>
    public const string Backup = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEtPiTKe06VvicqF0dGMtocG/B2etrl9YGGOk7QTMiIAq0Y0wjmjIkgnEKcKds3IFcvzvDRyM9is4sGOJLq3+qPw==";

    /// <summary>Both keys, or nothing while one of them is missing.</summary>
    public static IReadOnlyList<string> All { get; } = Main.Length > 0 && Backup.Length > 0 ? [Main, Backup] : [];
}
