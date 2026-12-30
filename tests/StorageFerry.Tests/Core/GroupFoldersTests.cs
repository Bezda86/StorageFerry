// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>Folders derived from the root folders and the folder names (docs/rozbor_m1b.md, 2.2) and the rules for paths (4.2).</summary>
public sealed class GroupFoldersTests
{
    private static readonly FolderNames Czech = new()
    {
        ServerBackup = "Záloha",
        Current = "Aktuální",
        Working = "Pracovní",
        Backup = "Záloha",
        Archive = "Archiv",
    };

    private static FolderGroup Sklep(string nas = @"\\NAS\Kopie\UKÁZKA 1") => new()
    {
        Name = "UKÁZKA 1",
        ServerRoot = @"\\server\Sklep\UKÁZKA 1",
        PcRoot = @"D:\Úkoly\UKÁZKA 1",
        NasRoot = nas,
    };

    [Fact]
    public void AllFoldersOfTheGroup_AsInTheAnalysis()
    {
        var folders = GroupFolders.For(Sklep(), Czech);

        Assert.Equal(
            new[]
            {
                (FolderPlace.Server, FolderKind.ServerMain, @"\\server\Sklep\UKÁZKA 1"),
                (FolderPlace.Server, FolderKind.ServerBackup, @"\\server\Sklep\UKÁZKA 1\Záloha"),
                (FolderPlace.Pc, FolderKind.Root, @"D:\Úkoly\UKÁZKA 1"),
                (FolderPlace.Pc, FolderKind.Current, @"D:\Úkoly\UKÁZKA 1\Aktuální"),
                (FolderPlace.Pc, FolderKind.Working, @"D:\Úkoly\UKÁZKA 1\Pracovní"),
                (FolderPlace.Pc, FolderKind.Backup, @"D:\Úkoly\UKÁZKA 1\Záloha"),
                (FolderPlace.Pc, FolderKind.Archive, @"D:\Úkoly\UKÁZKA 1\Archiv"),
                (FolderPlace.Nas, FolderKind.Root, @"\\NAS\Kopie\UKÁZKA 1"),
                (FolderPlace.Nas, FolderKind.Current, @"\\NAS\Kopie\UKÁZKA 1\Aktuální"),
                (FolderPlace.Nas, FolderKind.Working, @"\\NAS\Kopie\UKÁZKA 1\Pracovní"),
                (FolderPlace.Nas, FolderKind.Backup, @"\\NAS\Kopie\UKÁZKA 1\Záloha"),
                (FolderPlace.Nas, FolderKind.Archive, @"\\NAS\Kopie\UKÁZKA 1\Archiv"),
            },
            folders.All.Select(f => (f.Place, f.Kind, f.Path!)));
        Assert.True(folders.HasNas);
    }

    [Fact]
    public void PathsOfTheFile()
    {
        var folders = GroupFolders.For(Sklep(), Czech);

        Assert.Equal(@"\\server\Sklep\UKÁZKA 1\Seznam nářadí.ods", folders.ServerFile("Seznam nářadí.ods"));
        Assert.Equal(@"D:\Úkoly\UKÁZKA 1\Pracovní\Seznam nářadí.ods", folders.PcWorkingFile(" Seznam nářadí.ods "));
        Assert.Equal(@"\\NAS\Kopie\UKÁZKA 1\Aktuální\Seznam.ods", folders.FilePath(FolderPlace.Nas, FolderKind.Current, "Seznam.ods"));
        Assert.Null(folders.ServerFile(""));
        Assert.Null(folders.ServerFile(@"Sklep\Seznam.ods"));
    }

    [Fact]
    public void WithoutNasRoot_NasFoldersAreNull()
    {
        var folders = GroupFolders.For(Sklep(nas: ""), Czech);

        Assert.False(folders.HasNas);
        Assert.All(folders.All.Where(f => f.Place == FolderPlace.Nas), f => Assert.Null(f.Path));
        Assert.NotNull(folders.PathOf(FolderPlace.Pc, FolderKind.Working));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Úkoly")]
    [InlineData(@"\\server")]
    public void RootThatIsNotFull_GivesNoPaths(string root)
    {
        var group = Sklep();
        group.PcRoot = root;

        var folders = GroupFolders.For(group, Czech);

        Assert.All(folders.All.Where(f => f.Place == FolderPlace.Pc), f => Assert.Null(f.Path));
        Assert.Null(folders.PcWorkingFile("Seznam.ods"));
    }

    [Fact]
    public void InvalidFolderName_GivesNoPathOfThatFolder()
    {
        var names = Czech.Clone();
        names.Working = "Prac/ovní";

        var folders = GroupFolders.For(Sklep(), names);

        Assert.Null(folders.PathOf(FolderPlace.Pc, FolderKind.Working));
        Assert.Equal(@"D:\Úkoly\UKÁZKA 1\Aktuální", folders.PathOf(FolderPlace.Pc, FolderKind.Current));
    }

    [Fact]
    public void RootIsWrittenAsWindowsUnderstandsIt()
    {
        var group = Sklep();
        group.PcRoot = @" D:/Úkoly//X\..\UKÁZKA 1\ ";

        Assert.Equal(@"D:\Úkoly\UKÁZKA 1\Aktuální", GroupFolders.For(group, Czech).PathOf(FolderPlace.Pc, FolderKind.Current));
    }

    /// <summary>A managed folder lies directly in the main folder on the server and in the root folders on the PC and the NAS (docs/rozbor_m3b.md, 2).</summary>
    [Fact]
    public void PathsOfManagedFolder()
    {
        var folders = GroupFolders.For(Sklep(), Czech);

        Assert.Equal(@"\\server\Sklep\UKÁZKA 1\Originals", folders.ManagedFolderPath(FolderPlace.Server, "Originals"));
        Assert.Equal(@"D:\Úkoly\UKÁZKA 1\Originals", folders.ManagedFolderPath(FolderPlace.Pc, " Originals "));
        Assert.Equal(@"\\NAS\Kopie\UKÁZKA 1\Originals", folders.ManagedFolderPath(FolderPlace.Nas, "Originals"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"Fotky\2026")]
    [InlineData("..")]
    [InlineData("Fotky.")]
    public void InvalidNameOfManagedFolder_GivesNoPath(string name)
    {
        var folders = GroupFolders.For(Sklep(), Czech);

        Assert.All(new[] { FolderPlace.Server, FolderPlace.Pc, FolderPlace.Nas }, place => Assert.Null(folders.ManagedFolderPath(place, name)));
    }

    [Fact]
    public void ManagedFolderWithoutRootFolder_HasNoPathThere()
    {
        var group = Sklep(nas: "");
        group.ServerRoot = "Sklep";

        var folders = GroupFolders.For(group, Czech);

        Assert.Null(folders.ManagedFolderPath(FolderPlace.Server, "Originals"));
        Assert.Equal(@"D:\Úkoly\UKÁZKA 1\Originals", folders.ManagedFolderPath(FolderPlace.Pc, "Originals"));
        Assert.Null(folders.ManagedFolderPath(FolderPlace.Nas, "Originals"));
    }

    [Theory]
    [InlineData(@"D:\Úkoly\UKÁZKA 1", true)]
    [InlineData(@"\\server\Sklep", true)]
    [InlineData("//server/Sklep/UKÁZKA 1", true)]
    [InlineData(@"D:\", true)]
    [InlineData(@"D:\Úkoly\UKÁZKA 1.", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    [InlineData("Úkoly", false)]
    [InlineData(@"\Úkoly", false)]
    [InlineData("D:Úkoly", false)]
    [InlineData(@"\\server", false)]
    [InlineData(@"\\server\", false)]
    [InlineData(@"\\?\D:\Úkoly", false)]
    [InlineData(@"\\.\D:\Úkoly", false)]
    public void IsFullPath(string? path, bool expected) => Assert.Equal(expected, PathRules.IsFullPath(path));

    [Theory]
    [InlineData(@"D:\Úkoly\UKÁZKA 1", @"d:\ÚKOLY\ukázka 1\", true)]
    [InlineData(@"\\server\Sklep\UKÁZKA 1", @"\\SERVER\sklep\UKÁZKA 1", true)]
    [InlineData(@"\\server\Sklep\..\..\x", @"\\server\Sklep\x", true)]
    [InlineData(@"D:\Úkoly\UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1\Pracovní", true)]
    [InlineData(@"D:\", @"D:\Úkoly", true)]
    [InlineData(@"D:\Úkoly\UKÁZKA", @"D:\Úkoly\UKÁZKA 1", false)]
    [InlineData(@"D:\Úkoly", @"E:\Úkoly", false)]
    [InlineData(@"U:\Sklep\UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", false)]
    public void Overlap(string a, string b, bool expected)
    {
        Assert.Equal(expected, PathRules.Overlap(a, b));
        Assert.Equal(expected, PathRules.Overlap(b, a));
    }

    [Theory]
    [InlineData(@"\\server\Sklep\UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1\Seznam.ods", true)]
    [InlineData(@"\\server\Sklep\UKÁZKA 1\", @"\\SERVER\sklep\ukázka 1\Seznam.ods", true)]
    [InlineData(@"\\server\Sklep\UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1\Podsložka\Seznam.ods", false)]
    [InlineData(@"\\server\Sklep\UKÁZKA 1", @"\\server\Sklep\Seznam.ods", false)]
    [InlineData(@"\\server\Sklep\UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1 2\Seznam.ods", false)]
    public void IsDirectlyIn(string folder, string file, bool expected) => Assert.Equal(expected, PathRules.IsDirectlyIn(folder, file));

    [Theory]
    [InlineData("Seznam nářadí.ods", true)]
    [InlineData("Aktuální", true)]
    [InlineData(".~lock", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("Seznam.", false)]
    [InlineData(@"a\b", false)]
    [InlineData("a/b", false)]
    [InlineData("a:b", false)]
    [InlineData("a*b", false)]
    [InlineData("a?b", false)]
    [InlineData("a\"b", false)]
    [InlineData("a<b", false)]
    [InlineData("a>b", false)]
    [InlineData("a|b", false)]
    [InlineData("a\tb", false)]
    public void IsValidName(string name, bool expected) => Assert.Equal(expected, PathRules.IsValidName(name));

    [Theory]
    [InlineData(@"\\server\Data\Úkoly", DriveType.Fixed, null, true)]
    [InlineData("//server/Data/Úkoly", DriveType.Fixed, null, true)]
    [InlineData(@"P:\Úkoly", DriveType.Network, @"\\server\Data", true)]
    [InlineData(@"P:\Úkoly", DriveType.Network, null, true)]
    [InlineData(@"D:\Úkoly", DriveType.Fixed, null, false)]
    [InlineData(@"E:\Úkoly", DriveType.Removable, null, false)]
    [InlineData(@"X:\Úkoly", DriveType.NoRootDirectory, null, false)]
    [InlineData(@"Z:\Úkoly", DriveType.NoRootDirectory, @"\\server\Data", true)]
    public void IsOnNetwork(string path, DriveType type, string? uncPath, bool expected)
    {
        var drives = new FakeDriveLookup().Drive(path[..1], type, uncPath);

        Assert.Equal(expected, PathRules.IsOnNetwork(path, drives));
    }
}
