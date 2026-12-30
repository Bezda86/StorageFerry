// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Reflection;

namespace StorageFerry.Core;

/// <summary>
/// Version of the application and the commit it was built from, shown to the user as "Version 0.1.0 (1a2b3c4)".
/// </summary>
/// <param name="Version">Version from Directory.Build.props, e.g. 0.1.0.</param>
/// <param name="Commit">Beginning of the commit hash, e.g. 1a2b3c4; null when the build did not know the commit.</param>
public sealed record AppVersion(string Version, string? Commit)
{
    /// <summary>Number of characters of the commit hash shown to the user, as in git log --oneline.</summary>
    public const int CommitLength = 7;

    /// <summary>
    /// Reads the version from the informational version of the assembly. When the solution is built in a Git
    /// repository, the .NET SDK (Source Link) writes it as "0.1.0+&lt;commit hash&gt;"; without .git only as "0.1.0".
    /// </summary>
    public static AppVersion FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var informationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return Parse(informationalVersion ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0");
    }

    /// <summary>
    /// Splits an informational version such as "0.1.0+1a2b3c4d…" into the version 0.1.0 and the commit 1a2b3c4.
    /// Build metadata after "+" that is not a commit hash is left out.
    /// </summary>
    public static AppVersion Parse(string informationalVersion)
    {
        ArgumentNullException.ThrowIfNull(informationalVersion);

        var separator = informationalVersion.IndexOf('+');
        if (separator < 0)
            return new AppVersion(informationalVersion.Trim(), null);

        var version = informationalVersion[..separator].Trim();
        var metadata = informationalVersion[(separator + 1)..].Trim();
        return new AppVersion(version, IsCommitHash(metadata) ? metadata[..CommitLength] : null);
    }

    private static bool IsCommitHash(string text) =>
        text.Length >= CommitLength && text.All(char.IsAsciiHexDigit);
}
