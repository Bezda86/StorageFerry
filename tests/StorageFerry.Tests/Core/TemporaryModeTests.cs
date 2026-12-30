// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>Server of a path and the comparison of servers (docs/rozbor_m1c.md, 3.1); the drives come from the test.</summary>
public sealed class PathServerTests
{
    [Theory]
    [InlineData(@"\\NAS\Kopie\UKÁZKA 1", "NAS")]
    [InlineData("//NAS/Kopie/UKÁZKA 1", "NAS")]
    [InlineData(@"  \\server.firma.local\Sklep\UKÁZKA 1  ", "server.firma.local")]
    public void UncPath_ServerFromItsTextWithoutAskingWindows(string path, string server)
    {
        var drives = new FakeDriveLookup();

        Assert.Equal(PathServer.On(server), PathRules.ServerOf(path, drives));
        Assert.Equal(0, drives.UncQueries);
    }

    [Fact]
    public void ConnectedNetworkDrive_ServerFromItsUncPath() =>
        Assert.Equal(PathServer.On("NAS"), PathRules.ServerOf(@"U:\UKÁZKA 1", new FakeDriveLookup().Network("U", @"\\NAS\Kopie")));

    [Fact]
    public void RememberedDriveNotConnectedNow_ServerFromItsUncPath() =>
        Assert.Equal(PathServer.On("server"), PathRules.ServerOf(@"Z:\Úkoly", new FakeDriveLookup().Disconnected("Z", @"\\server\Data\Úkoly")));

    [Theory]
    [InlineData(DriveType.Fixed)]
    [InlineData(DriveType.Removable)]
    [InlineData(DriveType.CDRom)]
    [InlineData(DriveType.Ram)]
    public void DiskOfThisComputer_IsLocal(DriveType type)
    {
        var drives = new FakeDriveLookup().Drive("D", type, @"\\server\Data");

        Assert.Equal(PathServer.Local, PathRules.ServerOf(@"D:\Úkoly\UKÁZKA 1", drives));
        Assert.Equal(0, drives.UncQueries);
    }

    [Theory]
    [InlineData(DriveType.NoRootDirectory, null)]
    [InlineData(DriveType.Network, null)]
    [InlineData(DriveType.Network, "")]
    [InlineData(DriveType.Network, "U:")]
    [InlineData(DriveType.Network, @"\\")]
    public void DriveWithoutUncPath_IsUnknown(DriveType type, string? uncPath) =>
        Assert.Equal(PathServer.Unknown, PathRules.ServerOf(@"U:\UKÁZKA 1", new FakeDriveLookup().Drive("U", type, uncPath)));

    [Theory]
    [InlineData("server", "server", true)]
    [InlineData("server", "SERVER", true)]
    [InlineData("server", "server.firma.local", true)]
    [InlineData("Server.firma.local", "server.jina.local", true)]
    [InlineData("server.", "server", true)]
    [InlineData("server@SSL", "server", true)]
    [InlineData("server@8080", "server.firma.local", true)]
    [InlineData("server", "NAS", false)]
    [InlineData("server1", "server", false)]
    [InlineData("192.0.2.10", "192.0.2.10", true)]
    [InlineData("192.0.2.10", "192.0.2.11", false)]
    [InlineData("192.0.2.10", "192", false)]
    [InlineData("fe80--1.ipv6-literal.net", "fe80--1", false)]
    public void SameServer(string first, string second, bool expected)
    {
        Assert.Equal(expected, PathRules.SameServer(first, second));
        Assert.Equal(expected, PathRules.SameServer(second, first));
    }

    /// <summary>A known limit (docs/rozbor_m1c.md, 3.2): an IP address and the name of the same server are not recognized without the DNS.</summary>
    [Fact]
    public void IpAddressAndName_AreNotRecognizedAsTheSameServer() =>
        Assert.False(PathRules.SameServer("192.0.2.10", "server"));
}

/// <summary>
/// Checks of the settings in the temporary mode with the working folders on the NAS (docs/rozbor_m1c.md, 3). U: is the
/// NAS (\\NAS\Kopie) and P: the company server (\\server\Sklep); the texts are compared through their keys.
/// </summary>
public sealed class TemporaryModeSettingsTests
{
    private static FolderGroup Group(string name, string server, string working, string nas = "") =>
        new() { Name = name, ServerRoot = server, PcRoot = working, NasRoot = nas };

    private static AppSettings Mode(params FolderGroup[] groups) => new() { Groups = groups.ToList(), WorkingFoldersOnNas = true };

    private static FakeDriveLookup Drives() => new FakeDriveLookup().Network("U", @"\\NAS\Kopie").Network("P", @"\\server\Sklep");

    private static IReadOnlyList<string> Validate(AppSettings settings) => settings.Validate(Drives());

    private static string Format(string text, params object[] arguments) => TextFormat.Format(text, arguments);

    [Theory]
    [InlineData(@"\\server\Sklep\UKÁZKA 1", @"\\NAS\Kopie\UKÁZKA 1")]
    [InlineData(@"\\server\Sklep\UKÁZKA 1", @"U:\UKÁZKA 1")]
    [InlineData(@"P:\UKÁZKA 1", @"U:\UKÁZKA 1")]
    [InlineData(@"P:\UKÁZKA 1", @"\\NAS\Kopie\UKÁZKA 1")]
    public void WorkingFoldersOnNas_AreAllRight(string server, string working) =>
        Assert.Empty(Validate(Mode(Group("UKÁZKA 1", server, working))));

    [Fact]
    public void WorkingFoldersOnLocalDisk_AreAllRightToo() =>
        Assert.Empty(Validate(Mode(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1"))));

    /// <summary>The main folder and the working folders in both ways of writing: UNC path and drive letter.</summary>
    [Theory]
    [InlineData(@"\\server\Sklep\UKÁZKA 1", @"\\server\Data\UKÁZKA 1", "server")]
    [InlineData(@"\\server\Sklep\UKÁZKA 1", @"P:\Úkoly\UKÁZKA 1", "server")]
    [InlineData(@"P:\UKÁZKA 1", @"\\SERVER\Data\UKÁZKA 1", "SERVER")]
    [InlineData(@"P:\UKÁZKA 1", @"Q:\Úkoly\UKÁZKA 1", "Server")]
    public void WorkingFoldersOnServerOfMainFolder_ReportError(string server, string working, string serverName)
    {
        var settings = Mode(Group("UKÁZKA 1", server, working));

        var errors = settings.Validate(Drives().Network("Q", @"\\Server\Data"));

        Assert.Equal(Format(Strings.Settings_Error_WorkingRootOnServer, "UKÁZKA 1", working, serverName, "UKÁZKA 1"), Assert.Single(errors));
    }

    [Fact]
    public void WorkingFoldersOnServerOfMainFolderOfOtherGroup_ReportError()
    {
        var errors = Validate(Mode(
            Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"U:\UKÁZKA 1"),
            Group("Kancelář", @"\\druhy\Kancelar", @"\\server\Data\Kancelář")));

        Assert.Equal(Format(Strings.Settings_Error_WorkingRootOnServer, "Kancelář", @"\\server\Data\Kancelář", "server", "UKÁZKA 1"), Assert.Single(errors));
    }

    [Fact]
    public void ShortAndFullNameOfServer_AreTheSameServer()
    {
        var errors = Validate(Mode(Group("UKÁZKA 1", @"\\server.firma.local\Sklep\UKÁZKA 1", @"\\SERVER\Data\UKÁZKA 1")));

        Assert.Equal(Format(Strings.Settings_Error_WorkingRootOnServer, "UKÁZKA 1", @"\\SERVER\Data\UKÁZKA 1", "SERVER", "UKÁZKA 1"), Assert.Single(errors));
    }

    [Fact]
    public void RememberedDriveNotConnectedNow_IsCheckedByItsUncPath()
    {
        var settings = Mode(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"Z:\Úkoly\UKÁZKA 1"));

        var errors = settings.Validate(Drives().Disconnected("Z", @"\\server\Data"));

        Assert.Equal(Format(Strings.Settings_Error_WorkingRootOnServer, "UKÁZKA 1", @"Z:\Úkoly\UKÁZKA 1", "server", "UKÁZKA 1"), Assert.Single(errors));
    }

    [Theory]
    [InlineData(DriveType.Network)]
    [InlineData(DriveType.NoRootDirectory)]
    public void ServerOfWorkingFoldersUnknown_ReportsError(DriveType type)
    {
        var settings = Mode(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"X:\UKÁZKA 1"));

        var errors = settings.Validate(Drives().Drive("X", type));

        Assert.Equal(Format(Strings.Settings_Error_ServerOfPathUnknown, "UKÁZKA 1", @"X:\UKÁZKA 1"), Assert.Single(errors));
    }

    [Fact]
    public void ServerOfMainFolderUnknown_ReportsErrorWhenWorkingFoldersAreOnServer()
    {
        var settings = Mode(Group("UKÁZKA 1", @"X:\Sklep\UKÁZKA 1", @"U:\UKÁZKA 1"));

        var errors = settings.Validate(Drives().Drive("X", DriveType.NoRootDirectory));

        Assert.Equal(Format(Strings.Settings_Error_ServerOfPathUnknown, "UKÁZKA 1", @"X:\Sklep\UKÁZKA 1"), Assert.Single(errors));
    }

    [Fact]
    public void ServerOfMainFolderUnknown_DoesNotMatterForLocalWorkingFolders()
    {
        var settings = Mode(Group("UKÁZKA 1", @"X:\Sklep\UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1"));

        Assert.Empty(settings.Validate(Drives().Drive("X", DriveType.NoRootDirectory)));
    }

    [Fact]
    public void MainFolderWithUnknownServer_IsReportedOnce()
    {
        var settings = Mode(
            Group("UKÁZKA 1", @"X:\Sklep\UKÁZKA 1", @"U:\UKÁZKA 1"),
            Group("Kancelář", @"\\druhy\Kancelar", @"U:\Kancelář"));

        var errors = settings.Validate(Drives().Drive("X", DriveType.NoRootDirectory));

        Assert.Equal(Format(Strings.Settings_Error_ServerOfPathUnknown, "UKÁZKA 1", @"X:\Sklep\UKÁZKA 1"), Assert.Single(errors));
    }

    [Theory]
    [InlineData(@"\\NAS\Zrcadlo\UKÁZKA 1")]
    [InlineData("Zrcadlo")]
    public void RootFolderOnNasFilledIn_ReportsError(string nas)
    {
        var errors = Validate(Mode(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"U:\UKÁZKA 1", nas)));

        Assert.Equal(Format(Strings.Settings_Error_NasRootInTemporaryMode, "UKÁZKA 1", nas), Assert.Single(errors));
    }

    [Fact]
    public void AutomaticSynchronizationOn_ReportsErrorAtTheEnd()
    {
        var settings = Mode(Group("", @"\\server\Sklep\UKÁZKA 1", @"U:\UKÁZKA 1"));
        settings.AutoSyncToNas = true;

        var errors = Validate(settings);

        Assert.Equal(
            new[]
            {
                Format(Strings.Settings_Error_GroupNameMissing, 1),
                Strings.Settings_Error_AutoSyncInTemporaryMode,
            },
            errors);
    }

    [Fact]
    public void ErrorsOfGroupComeInOrder()
    {
        var settings = Mode(Group("UKÁZKA 1", "", @"X:\UKÁZKA 1", @"\\NAS\Zrcadlo"));

        var errors = settings.Validate(Drives().Drive("X", DriveType.NoRootDirectory));

        Assert.Equal(
            new[]
            {
                Format(Strings.Settings_Error_ServerRootNotFull, "UKÁZKA 1"),
                Format(Strings.Settings_Error_ServerOfPathUnknown, "UKÁZKA 1", @"X:\UKÁZKA 1"),
                Format(Strings.Settings_Error_NasRootInTemporaryMode, "UKÁZKA 1", @"\\NAS\Zrcadlo"),
            },
            errors);
    }

    [Fact]
    public void RootFoldersMustStillNotOverlap()
    {
        var errors = Validate(Mode(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1\Pracovní")));

        Assert.Contains(Format(Strings.Settings_Error_RootsOverlap, "UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", "UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1\Pracovní"), errors);
        Assert.Contains(Format(Strings.Settings_Error_WorkingRootOnServer, "UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1\Pracovní", "server", "UKÁZKA 1"), errors);
    }

    [Fact]
    public void OutsideTheMode_OnlyTheRulesOfM1bApply()
    {
        var settings = new AppSettings
        {
            Groups = [Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"U:\UKÁZKA 1", @"\\NAS\Zrcadlo\UKÁZKA 1")],
            AutoSyncToNas = true,
        };

        var errors = Validate(settings);

        Assert.Equal(Format(Strings.Settings_Error_PcRootOnNetwork, "UKÁZKA 1", @"U:\UKÁZKA 1"), Assert.Single(errors));
    }

    [Fact]
    public void EachDriveIsAskedOncePerCheck()
    {
        var drives = Drives();
        var settings = Mode(
            Group("A", @"P:\A", @"U:\A"),
            Group("B", @"P:\B", @"U:\B"),
            Group("C", @"P:\C", @"U:\C"));

        Assert.Empty(settings.Validate(drives));
        Assert.Equal(2, drives.UncQueries);
    }
}
