// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core;

namespace StorageFerry.Tests.Core;

public sealed class StartupArgumentsTests
{
    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--restart" }, true)]
    [InlineData(new[] { "--lang", "de", "--RESTART" }, true)]
    [InlineData(new[] { "--restarted" }, false)]
    public void IsRestart(string[] args, bool expected) => Assert.Equal(expected, StartupArguments.IsRestart(args));

    [Theory]
    [InlineData(new string[0], null)]
    [InlineData(new[] { "--lang", "de" }, null)]
    [InlineData(new[] { "--data", @"D:\Zkoušky\StorageFerry" }, @"D:\Zkoušky\StorageFerry")]
    [InlineData(new[] { @"--data=D:\Zkoušky" }, @"D:\Zkoušky")]
    [InlineData(new[] { "--data", @"D:\První", "--data", @"D:\Druhá" }, @"D:\Druhá")]
    [InlineData(new[] { "--data", @"  \\NAS\Zkoušky  " }, @"\\NAS\Zkoušky")]
    [InlineData(new[] { "--data" }, "")]
    public void DataFolder(string[] args, string? expected) => Assert.Equal(expected, StartupArguments.DataFolder(args));

    [Fact]
    public void DataFolder_ExpandsEnvironmentVariables()
    {
        var expected = Path.Combine(Environment.GetEnvironmentVariable("TEMP")!, "StorageFerry-test");

        Assert.Equal(expected, StartupArguments.DataFolder(["--data", @"%TEMP%\StorageFerry-test"]));
    }

    [Theory]
    [InlineData(@"D:\Zkoušky\StorageFerry", true)]
    [InlineData(@"\\NAS\Zkoušky", true)]
    [InlineData(@"Zkoušky", false)]
    [InlineData(@"D:Zkoušky", false)]
    [InlineData("", false)]
    [InlineData("--lang", false)]
    public void IsValidDataFolder_NeedsFullPath(string folder, bool expected) =>
        Assert.Equal(expected, StartupArguments.IsValidDataFolder(folder));

    [Theory]
    [InlineData(new string[0], new[] { "--restart" })]
    [InlineData(new[] { "--lang", "de" }, new[] { "--restart" })]
    [InlineData(new[] { "--lang=cs", "--restart" }, new[] { "--restart" })]
    [InlineData(new[] { "--data", @"D:\Zkoušky", "--lang", "de" }, new[] { "--data", @"D:\Zkoušky", "--restart" })]
    [InlineData(new[] { "--data", "--lang", "--lang", "cs" }, new[] { "--data", "--lang", "--restart" })]
    [InlineData(new[] { "--other", "--lang" }, new[] { "--other", "--restart" })]
    public void ForRestart_DropsLanguageKeepsDataAndAddsOneRestart(string[] args, string[] expected) =>
        Assert.Equal(expected, StartupArguments.ForRestart(args));

    /// <summary>The new version starts as this one did: with its data and also its language (docs/rozbor_m5.md, 5.2).</summary>
    [Theory]
    [InlineData(new string[0], new[] { "--restart" })]
    [InlineData(new[] { "--data", @"D:\Zkoušky a pokusy", "--lang", "de" }, new[] { "--data", @"D:\Zkoušky a pokusy", "--lang", "de", "--restart" })]
    [InlineData(new[] { "--lang=cs", "--restart", @"--data=D:\Zkoušky" }, new[] { "--lang=cs", @"--data=D:\Zkoušky", "--restart" })]
    [InlineData(new[] { "--data", "--restart", "--RESTART" }, new[] { "--data", "--restart", "--restart" })]
    [InlineData(new[] { "--lang", "--restart" }, new[] { "--lang", "--restart", "--restart" })]
    [InlineData(new[] { "--lang" }, new[] { "--lang", "--restart" })]
    public void ForUpdate_KeepsEverythingAndAddsOneRestart(string[] args, string[] expected) =>
        Assert.Equal(expected, StartupArguments.ForUpdate(args));
}
