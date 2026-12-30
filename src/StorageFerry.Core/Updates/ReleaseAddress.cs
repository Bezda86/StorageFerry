// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Updates;

/// <summary>Where the released versions of StorageFerry and its source code are (docs/rozbor_m5.md, 4 and 6.5).</summary>
public static class ReleaseAddress
{
    /// <summary>The page of the source code, for the user; the only one the application opens in the browser.</summary>
    public const string SourceCode = "https://github.com/Bezda86/StorageFerry";

    /// <summary>The page with all versions, for the user.</summary>
    public const string Page = "https://github.com/Bezda86/StorageFerry/releases/";

    /// <summary>The file with the signed list of the latest release.</summary>
    public const string List = Page + "latest/download/StorageFerry-releases.json";

    /// <summary>The package of a release; its tag is v and the version.</summary>
    public static string Of(Release release)
    {
        ArgumentNullException.ThrowIfNull(release);
        return $"{Page}download/v{release.Version}/{release.Package.FileName}";
    }
}
