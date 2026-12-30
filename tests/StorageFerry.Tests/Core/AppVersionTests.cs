// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core;

namespace StorageFerry.Tests.Core;

public sealed class AppVersionTests
{
    [Theory]
    [InlineData("0.1.0+1a2b3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d", "0.1.0", "1a2b3c4")]
    [InlineData("0.0.0+17307d7", "0.0.0", "17307d7")]
    [InlineData("1.0.0-beta.1+abcdef0123456789", "1.0.0-beta.1", "abcdef0")]
    [InlineData("0.2.1", "0.2.1", null)]
    [InlineData("0.1.0+local", "0.1.0", null)]
    [InlineData("0.1.0+abc12", "0.1.0", null)]
    [InlineData("0.1.0+", "0.1.0", null)]
    public void ParseSplitsVersionAndCommit(string informationalVersion, string version, string? commit) =>
        Assert.Equal(new AppVersion(version, commit), AppVersion.Parse(informationalVersion));

    [Fact]
    public void FromAssemblyReadsVersionOfBuild()
    {
        var assembly = typeof(AppVersion).Assembly;

        var version = AppVersion.FromAssembly(assembly);

        // All projects get the version from Directory.Build.props; the commit is known only in a Git repository.
        Assert.Equal(assembly.GetName().Version!.ToString(3), version.Version);
        Assert.True(version.Commit is null
            || (version.Commit.Length == AppVersion.CommitLength && version.Commit.All(char.IsAsciiHexDigit)));
    }
}
