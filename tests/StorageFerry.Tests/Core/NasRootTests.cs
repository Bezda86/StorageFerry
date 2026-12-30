// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The root folder on the NAS must not lie on the company server (docs/rozbor_m4.md, 11; CLAUDE.md, rule 5): checked when
/// the settings are saved and again before the first write of a synchronization. U: is the NAS (\\NAS\Kopie) and P: the
/// company server (\\server\Sklep); the texts are compared through their keys.
/// </summary>
public sealed class NasRootTests
{
    private const string Main = @"\\server\Sklep\UKÁZKA 1";
    private const string Pc = @"D:\Úkoly\UKÁZKA 1";

    private static FolderGroup Group(string name, string server, string pc, string nas) =>
        new() { Name = name, ServerRoot = server, PcRoot = pc, NasRoot = nas };

    private static AppSettings Settings(params FolderGroup[] groups) => new() { Groups = groups.ToList() };

    private static FakeDriveLookup Drives() => new FakeDriveLookup().Network("U", @"\\NAS\Kopie").Network("P", @"\\server\Sklep");

    private static string Format(string text, params object[] arguments) => TextFormat.Format(text, arguments);

    /// <summary>Both checks – when the settings are saved and before the first write – say the same about the root folders.</summary>
    private static IReadOnlyList<string> Check(AppSettings settings, IDriveLookup? drives = null)
    {
        var saved = settings.Validate(drives ?? Drives());
        var beforeWrite = settings.ValidateNasRoots(settings.Groups.Where(g => g.HasNasRoot), drives ?? Drives());
        Assert.Equal(saved, beforeWrite);
        return saved;
    }

    [Theory]
    [InlineData(Main, @"\\NAS\Prace\UKÁZKA 1")]
    [InlineData(Main, @"U:\UKÁZKA 1")]
    [InlineData(@"P:\UKÁZKA 1", @"U:\UKÁZKA 1")]
    [InlineData(@"P:\UKÁZKA 1", @"\\NAS\Prace\UKÁZKA 1")]
    public void OnAnotherServer_IsAllRight(string server, string nas) =>
        Assert.Empty(Check(Settings(Group("UKÁZKA 1", server, Pc, nas))));

    /// <summary>A disk of this computer, also a USB disk: the trials, and nothing on a server is written.</summary>
    [Theory]
    [InlineData(DriveType.Fixed)]
    [InlineData(DriveType.Removable)]
    public void OnADiskOfThisComputer_IsAllRight(DriveType type) =>
        Assert.Empty(Check(Settings(Group("UKÁZKA 1", Main, Pc, @"E:\Zrcadlo\UKÁZKA 1")), Drives().Drive("E", type)));

    /// <summary>The main folder and the root folder on the NAS in both ways of writing: UNC path and drive letter.</summary>
    [Theory]
    [InlineData(Main, @"\\server\data\Zrcadlo", "server")]
    [InlineData(Main, @"P:\Zrcadlo\UKÁZKA 1", "server")]
    [InlineData(@"P:\UKÁZKA 1", @"\\SERVER\data\Zrcadlo", "SERVER")]
    [InlineData(@"P:\UKÁZKA 1", @"Q:\Zrcadlo", "Server.firma.local")]
    public void OnTheServerOfTheMainFolder_ReportsError(string server, string nas, string serverName)
    {
        var errors = Check(Settings(Group("UKÁZKA 1", server, Pc, nas)), Drives().Network("Q", @"\\Server.firma.local\Data"));

        Assert.Equal(Format(Strings.Settings_Error_NasRootOnServer, "UKÁZKA 1", nas, serverName, "UKÁZKA 1"), Assert.Single(errors));
    }

    /// <summary>The company server of any group counts, also of one without a root folder on the NAS.</summary>
    [Fact]
    public void OnTheServerOfTheMainFolderOfOtherGroup_ReportsError()
    {
        var errors = Check(Settings(
            Group("UKÁZKA 1", Main, Pc, ""),
            Group("Kancelář", @"\\druhy\Kancelar", @"D:\Úkoly\Kancelář", @"\\server\Zrcadlo\Kancelář")));

        Assert.Equal(Format(Strings.Settings_Error_NasRootOnServer, "Kancelář", @"\\server\Zrcadlo\Kancelář", "server", "UKÁZKA 1"), Assert.Single(errors));
    }

    /// <summary>A letter Windows does not know the network path for may lead to the company server.</summary>
    [Theory]
    [InlineData(DriveType.Network)]
    [InlineData(DriveType.NoRootDirectory)]
    public void ServerUnknown_ReportsError(DriveType type)
    {
        var errors = Check(Settings(Group("UKÁZKA 1", Main, Pc, @"X:\UKÁZKA 1")), Drives().Drive("X", type));

        Assert.Equal(Format(Strings.Settings_Error_NasServerUnknown, "UKÁZKA 1", @"X:\UKÁZKA 1"), Assert.Single(errors));
    }

    /// <summary>The NAS is off: where a remembered letter leads Windows knows without the network.</summary>
    [Fact]
    public void RememberedDriveNotConnectedNow_IsCheckedByItsUncPath()
    {
        var settings = Settings(Group("UKÁZKA 1", Main, Pc, @"Z:\UKÁZKA 1"));

        Assert.Empty(Check(settings, Drives().Disconnected("Z", @"\\NAS\Kopie")));
        Assert.Equal(
            Format(Strings.Settings_Error_NasRootOnServer, "UKÁZKA 1", @"Z:\UKÁZKA 1", "server", "UKÁZKA 1"),
            Assert.Single(Check(settings, Drives().Disconnected("Z", @"\\server\Data"))));
    }

    [Fact]
    public void ServerOfAMainFolderUnknown_ReportsErrorOnceWhenARootFolderOnTheNasIsOnAServer()
    {
        var drives = Drives().Drive("X", DriveType.NoRootDirectory);
        var settings = Settings(
            Group("UKÁZKA 1", @"X:\Sklep\UKÁZKA 1", Pc, @"U:\UKÁZKA 1"),
            Group("Kancelář", @"\\druhy\Kancelar", @"D:\Úkoly\Kancelář", @"U:\Kancelář"));

        Assert.Equal(Format(Strings.Settings_Error_NasServerUnknown, "UKÁZKA 1", @"X:\Sklep\UKÁZKA 1"), Assert.Single(Check(settings, drives)));
    }

    [Fact]
    public void ServerOfAMainFolderUnknown_DoesNotMatterForALocalRootFolderOnTheNas() =>
        Assert.Empty(Check(Settings(Group("UKÁZKA 1", @"X:\Sklep\UKÁZKA 1", Pc, @"E:\Zrcadlo")), Drives().Drive("X", DriveType.NoRootDirectory)));

    [Fact]
    public void NotAFullPath_ReportsError() =>
        Assert.Equal(Format(Strings.Settings_Error_NasRootNotFull, "UKÁZKA 1"), Assert.Single(Check(Settings(Group("UKÁZKA 1", Main, Pc, "Zrcadlo")))));

    /// <summary>A hand-edited settings.json: the mirror inside the folders on the PC would change them (rule 5).</summary>
    [Theory]
    [InlineData(Pc)]
    [InlineData(Pc + @"\Zrcadlo")]
    [InlineData(@"D:\Úkoly")]
    public void OverlappingTheFoldersOnThePc_ReportsError(string nas) =>
        Assert.Equal(Format(Strings.Settings_Error_RootsOverlap, "UKÁZKA 1", Pc, "UKÁZKA 1", nas), Assert.Single(Check(Settings(Group("UKÁZKA 1", Main, Pc, nas)))));

    [Fact]
    public void BeforeTheWrite_ADriveLetterMappedElsewhereMeanwhile_ReportsError()
    {
        var settings = Settings(Group("UKÁZKA 1", Main, Pc, @"U:\UKÁZKA 1"));
        var drives = Drives();
        Assert.Empty(settings.ValidateNasRoots(settings.Groups, drives));

        drives.Network("U", @"\\server\Sklep");
        Assert.Equal(
            Format(Strings.Settings_Error_NasRootOnServer, "UKÁZKA 1", @"U:\UKÁZKA 1", "server", "UKÁZKA 1"),
            Assert.Single(settings.ValidateNasRoots(settings.Groups, drives)));

        drives.Network("U", null);
        Assert.Equal(Format(Strings.Settings_Error_NasServerUnknown, "UKÁZKA 1", @"U:\UKÁZKA 1"), Assert.Single(settings.ValidateNasRoots(settings.Groups, drives)));
    }

    /// <summary>Only the root folders on the NAS are checked: a fault elsewhere in the settings does not stop the synchronization.</summary>
    [Fact]
    public void BeforeTheWrite_OtherFaultsDoNotMatter()
    {
        var settings = Settings(
            Group("UKÁZKA 1", Main, @"\\NAS\Prace\pc", @"U:\UKÁZKA 1"),
            Group("UKÁZKA 1", @"\\druhy\Kancelar", @"D:\Úkoly\Kancelář", ""),
            Group("Dílna", @"\\druhy\Kancelar\Dílna", @"D:\Úkoly\Kancelář\Dílna", ""));

        Assert.NotEmpty(settings.Validate(Drives()));
        Assert.Empty(settings.ValidateNasRoots([settings.Groups[0]], Drives()));
    }

    /// <summary>A main folder that is not a full path has no server: the check cannot say the NAS is not the company server.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("Sklep")]
    [InlineData(@"\\server")]
    public void BeforeTheWrite_AMainFolderWithoutAFullPath_ReportsError(string server)
    {
        var settings = Settings(Group("UKÁZKA 1", Main, Pc, @"U:\UKÁZKA 1"), Group("Dílna", server, @"D:\Úkoly\Dílna", ""));

        Assert.Equal(Format(Strings.Settings_Error_ServerRootNotFull, "Dílna"), Assert.Single(settings.ValidateNasRoots([settings.Groups[0]], Drives())));
    }

    [Fact]
    public void BeforeTheWrite_InTheTemporaryMode_ReportsError()
    {
        var settings = Settings(Group("UKÁZKA 1", Main, @"U:\UKÁZKA 1", @"\\NAS\Zrcadlo"));
        settings.WorkingFoldersOnNas = true;

        Assert.Equal(Format(Strings.Settings_Error_NasRootInTemporaryMode, "UKÁZKA 1", @"\\NAS\Zrcadlo"), Assert.Single(settings.ValidateNasRoots(settings.Groups, Drives())));
    }

    /// <summary>Without a root folder on the NAS on the network Windows is not asked for the drives of the main folders.</summary>
    [Fact]
    public void WithoutARootFolderOnTheNas_TheServersOfTheMainFoldersAreNotAskedFor()
    {
        var drives = Drives();

        Assert.Empty(Settings(Group("UKÁZKA 1", @"P:\UKÁZKA 1", Pc, "")).Validate(drives));
        Assert.Equal(0, drives.UncQueries);
    }
}
