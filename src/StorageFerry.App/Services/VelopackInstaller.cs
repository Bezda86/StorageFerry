// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.IO;
using StorageFerry.Core.Updates;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace StorageFerry.App.Services;

/// <summary>
/// The part of an update that Velopack does (docs/rozbor_m5.md, 2.3): it gets one package the application has chosen by the
/// signed list and is never asked to look for versions – that request would send the version, the system and a number of
/// this installation. It may be called only when Program has started it (<see cref="ProgramFolder.CanBeUpdated"/>).
/// </summary>
/// <param name="packageId">Name of the application for Velopack.</param>
/// <param name="restartArguments">Parameters of the new version (<see cref="Core.StartupArguments.ForUpdate"/>).</param>
public sealed class VelopackInstaller(string packageId, IReadOnlyList<string> restartArguments) : IUpdateInstaller
{
    /// <summary>Velopack and Update.exe write here.</summary>
    public string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "velopack", $"velopack_{packageId}.log");

    public string PathOf(ReleaseFile package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var folder = VelopackLocator.Current.PackagesDir ?? throw new InvalidOperationException("Velopack does not know the folder of the packages.");
        return Path.Combine(folder, package.FileName);
    }

    public Task PrepareAsync(Release release, Func<string, Task> download, CancellationToken cancellationToken) =>
        new UpdateManager(new OnePackage(download)).DownloadUpdatesAsync(new UpdateInfo(AssetOf(release), isDowngrade: false), cancelToken: cancellationToken);

    /// <summary>Its own window with the progress stays visible: when the replacement takes long, the user sees that something happens.</summary>
    public void Start(Release release) =>
        new UpdateManager(new OnePackage(_ => throw new NotSupportedException())).WaitExitThenApplyUpdates(AssetOf(release), silent: false, restart: true, [.. restartArguments]);

    private VelopackAsset AssetOf(Release release)
    {
        ArgumentNullException.ThrowIfNull(release);
        return new VelopackAsset
        {
            PackageId = packageId,
            Version = new SemanticVersion(release.Version.Major, release.Version.Minor, release.Version.Build),
            Type = VelopackAssetType.Full,
            FileName = release.Package.FileName,
            SHA256 = release.Package.Sha256,
            Size = release.Package.Size,
        };
    }

    /// <summary>Downloads only the package it was made for.</summary>
    private sealed class OnePackage(Func<string, Task> download) : IUpdateSource
    {
        public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null) =>
            throw new NotSupportedException();

        public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default) =>
            download(localFile);
    }
}
