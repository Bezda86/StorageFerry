// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Xml.Linq;
using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>The block About the application of the window Settings (docs/rozbor_m5.md, 6.5).</summary>
public sealed class AboutViewModelTests
{
    private readonly FakeShell _shell = new();

    /// <summary>The version like in the main window, and the .NET that really runs, not the one of the build.</summary>
    [Theory]
    [InlineData("1.0.0", "1a2b3c4", "StorageFerry 1.0.0 (1a2b3c4)")]
    [InlineData("0.4.3", null, "StorageFerry 0.4.3")]
    public void TheFirstLine_HasTheVersionAndTheRunningDotNet(string version, string? commit, string expected)
    {
        var about = new AboutViewModel(new AppVersion(version, commit), _shell);

        Assert.Equal($"{expected} · .NET {Environment.Version}", about.VersionText);
    }

    /// <summary>The author and the license are written at one place; the block takes them from the built application.</summary>
    [Fact]
    public void TheCopyright_IsTheOneOfTheBuild()
    {
        var copyright = XDocument.Load(Path.Combine(Repository.Root, "Directory.Build.props")).Descendants("Copyright").Single().Value;

        Assert.Contains("GNU GPL 3.0", copyright, StringComparison.Ordinal);
        Assert.Equal(copyright, new AboutViewModel(new AppVersion("1.0.0", null), _shell).Copyright);
    }

    [Fact]
    public void TheLink_OpensOnlyTheSourceCode()
    {
        var about = new AboutViewModel(new AppVersion("1.0.0", null), _shell);
        Assert.Equal(0, _shell.SourceCodeOpened);

        about.OpenSourceCodeCommand.Execute(null);

        Assert.Equal(1, _shell.SourceCodeOpened);
        Assert.Empty(_shell.Opened);
        Assert.Equal("https://github.com/Bezda86/StorageFerry", about.SourceCodeAddress);
    }

    [Fact]
    public void TheWindowSettings_ShowsTheBlockItGot()
    {
        var services = new SettingsTestServices().Build();
        using var settings = new SettingsViewModel(new AppSettings(), services, "settings.json");

        Assert.Same(services.About, settings.About);
    }
}
