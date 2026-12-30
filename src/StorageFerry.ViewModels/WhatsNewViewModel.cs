// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Localization;

namespace StorageFerry.ViewModels;

/// <summary>One version in the window What's new: "What's new in version 1.0.1" and its changes.</summary>
public sealed record VersionNewsViewModel(string Header, IReadOnlyList<string> Changes);

/// <summary>
/// The window What's new after the first start of a new version (docs/rozbor_m5.md, 6.3), only for reading. When some
/// versions were skipped, it has all of them, the newest first.
/// </summary>
public sealed class WhatsNewViewModel
{
    public WhatsNewViewModel(IEnumerable<VersionNews> news)
    {
        ArgumentNullException.ThrowIfNull(news);
        Versions = news.Select(version => new VersionNewsViewModel(TextFormat.Format(Strings.WhatsNew_Version, version.Version), version.Changes)).ToList();
    }

    public IReadOnlyList<VersionNewsViewModel> Versions { get; }
}
