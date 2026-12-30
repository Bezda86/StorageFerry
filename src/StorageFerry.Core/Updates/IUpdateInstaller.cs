// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Updates;

/// <summary>
/// What Velopack does for an update (docs/rozbor_m5.md, 2.3 and 5.2): it has a folder for the package, takes a new
/// Update.exe out of it and starts it. It decides nothing – which version it is and whether the package is the signed one
/// finds out <see cref="UpdateService"/>.
/// </summary>
public interface IUpdateInstaller
{
    /// <summary>The log of the installer, for the user after an update that did not happen.</summary>
    string LogPath { get; }

    /// <summary>Full path of the package on this computer; the file need not be there yet.</summary>
    string PathOf(ReleaseFile package);

    /// <summary>
    /// Prepares the package for the installation. A package that is already there is taken as it is, without a check.
    /// </summary>
    /// <param name="download">Downloads the package to the given path and checks it.</param>
    Task PrepareAsync(Release release, Func<string, Task> download, CancellationToken cancellationToken);

    /// <summary>
    /// Starts Update.exe: it waits until this application ends, replaces it with the package and starts the new version.
    /// </summary>
    void Start(Release release);
}
