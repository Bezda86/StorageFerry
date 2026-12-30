// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using StorageFerry.Core.Services;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;

namespace StorageFerry.App;

/// <summary>
/// The trial build of tools/vydani.ps1 -Zkouska (docs/rozbor_m5.md, 9.1), compiled instead of Distribution.cs. Its name
/// keeps it away from the real installation and its data, a folder stands for GitHub and the keys are those of the trial.
/// The signature, the hash and the installation are the same code as in the released application.
/// </summary>
internal static class Distribution
{
    public const string Name = "StorageFerryTest";

    /// <summary>The title of the main window says that this is the trial.</summary>
    static Distribution() =>
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (Application.Current.MainWindow is { } window)
                window.Title = window.Title.Replace(Strings.App_Name, Name, StringComparison.Ordinal);
        });

    public static IReadOnlyList<string> PublicKeys { get; } = [ValueOf("TrialKeyMain"), ValueOf("TrialKeyBackup")];

    public static IReleaseSource Source => new FolderReleases(ValueOf("TrialReleases"));

    /// <summary>The trial versions have no texts of their own.</summary>
    public static Func<Version, Version, IReadOnlyList<VersionNews>> NewsSince =>
        (last, running) => [new VersionNews(running, [TextFormat.Format(Strings.Log_Updated, last, running)])];

    /// <summary>What the script gave to the build.</summary>
    private static string ValueOf(string key) =>
        typeof(Distribution).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(value => value.Key == key).Value!;

    private sealed class FolderReleases(string folder) : IReleaseSource
    {
        public string Name => folder;

        public Task<Stream> OpenListAsync(CancellationToken cancellationToken) => OpenAsync(Distribution.Name + "-releases.json");

        public Task<Stream> OpenPackageAsync(Release release, CancellationToken cancellationToken) => OpenAsync(release.Package.FileName);

        private Task<Stream> OpenAsync(string fileName) => Task.Run<Stream>(() => FileOps.OpenShared(Path.Combine(folder, fileName)));
    }
}
