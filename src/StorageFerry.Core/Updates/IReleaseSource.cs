// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Updates;

/// <summary>
/// Where the released versions are: <see cref="GitHubReleases"/>. It only opens the files; what may be read from them and
/// what is checked is in <see cref="UpdateService"/>, so nothing changes when the tests give a source of their own.
/// </summary>
public interface IReleaseSource
{
    /// <summary>The name for the message that it does not answer.</summary>
    string Name { get; }

    /// <summary>Opens the file with the signed list.</summary>
    Task<Stream> OpenListAsync(CancellationToken cancellationToken);

    /// <summary>Opens the package of a release from the signed list.</summary>
    Task<Stream> OpenPackageAsync(Release release, CancellationToken cancellationToken);
}
