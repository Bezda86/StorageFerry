// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Reflection;
using System.Runtime.InteropServices;
using StorageFerry.Core;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// The block About the application of the window Settings (docs/rozbor_m5.md, 6.5): what exactly runs, its author and
/// license and the way to its source code. The GNU GPL asks for such a notice in the windows (section 5).
/// </summary>
public sealed class AboutViewModel
{
    public AboutViewModel(AppVersion version, IShellService shell)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(shell);

        var number = version.Commit is null ? version.Version : $"{version.Version} ({version.Commit})";
        VersionText = $"{Strings.App_Name} {number} · {RuntimeInformation.FrameworkDescription}";
        OpenSourceCodeCommand = new RelayCommand(shell.OpenSourceCode);
    }

    /// <summary>
    /// "StorageFerry 1.0.0 (1a2b3c4) · .NET 10.0.16". The application brings its own .NET, so a fix of .NET comes only with
    /// a new build, and nowhere else is it to be seen which one runs.
    /// </summary>
    public string VersionText { get; }

    /// <summary>Author and license from Directory.Build.props, the same in every language and in every project.</summary>
    public string Copyright { get; } = typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;

    /// <summary>Tooltip of the link: the page it opens.</summary>
    public string SourceCodeAddress => ReleaseAddress.SourceCode;

    public RelayCommand OpenSourceCodeCommand { get; }
}
