// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using StorageFerry.Core.Updates;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Where the application runs from (docs/rozbor_m5.md, 2.4; CLAUDE.md, rule 14): Velopack is called only for the
/// installation or the portable folder on this computer the user may write to.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ProgramFolderTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly FakeDriveLookup _drives = new();

    public ProgramFolderTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "The paths are those of Windows.");

    public void Dispose() => _ws.Dispose();

    private string Root => Path.Combine(_ws.Root, "StorageFerry");

    /// <summary>The files of the installation and of the portable folder that matter here; returns the path of the program.</summary>
    private static string Package(string root)
    {
        TempWorkspace.WriteFile(Path.Combine(root, "Update.exe"), "Velopack");
        TempWorkspace.WriteFile(Path.Combine(root, "current", "sq.version"), "<package />");
        var program = Path.Combine(root, "current", "StorageFerry.exe");
        TempWorkspace.WriteFile(program, "StorageFerry");
        return program;
    }

    private static string[] FilesIn(string folder) =>
        Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void TheInstallationAndThePortableFolder_CanBeUpdated_AndNothingStaysThere()
    {
        var program = Package(Root);
        var before = FilesIn(_ws.Root);

        var folder = ProgramFolder.Of(program, _drives);

        Assert.Equal((UpdateObstacle.None, true, Root), (folder.Obstacle, folder.CanBeUpdated, folder.Root));
        Assert.Equal(before, FilesIn(_ws.Root));
    }

    /// <summary>A copy from Visual Studio or of the published folder alone: nothing next to it is touched.</summary>
    [Theory]
    [InlineData(@"StorageFerry\Update.exe")]
    [InlineData(@"StorageFerry\current\sq.version")]
    public void WithoutAFileOfVelopack_ItIsNotPackaged(string missing)
    {
        var program = Package(Root);
        File.Delete(Path.Combine(_ws.Root, missing));

        AssertNotPackaged(program);
    }

    [Fact]
    public void AnotherPlaceOfTheProgram_IsNotPackaged()
    {
        Package(Root);
        var other = Path.Combine(Root, "bin", "StorageFerry.exe");
        TempWorkspace.WriteFile(other, "StorageFerry");
        TempWorkspace.WriteFile(Path.Combine(Root, "bin", "sq.version"), "<package />");

        AssertNotPackaged(other);
        AssertNotPackaged(Path.Combine(Root, "Update.exe"));
        AssertNotPackaged(@"C:\StorageFerry.exe");
        AssertNotPackaged("StorageFerry.exe");
        AssertNotPackaged(string.Empty);
        AssertNotPackaged(null);
    }

    private void AssertNotPackaged(string? program)
    {
        var folder = ProgramFolder.Of(program, _drives);
        Assert.Equal((UpdateObstacle.NotPackaged, false, null), (folder.Obstacle, folder.CanBeUpdated, folder.Root));
        Assert.False(folder.Contains(Root));
    }

    /// <summary>On a network drive nothing is written, not even the file that finds out whether it is possible (CLAUDE.md, rule 1).</summary>
    [Fact]
    public void OnTheNetwork_ItCannotBeUpdated_AndNothingIsWritten()
    {
        var program = Package(Root);
        var old = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(Root, old);
        _drives.Network(Path.GetPathRoot(Root)![..1], @"\\NAS\Kopie");

        var folder = ProgramFolder.Of(program, _drives);

        Assert.Equal((UpdateObstacle.OnNetwork, false, Root), (folder.Obstacle, folder.CanBeUpdated, folder.Root));
        Assert.Equal(old, Directory.GetLastWriteTimeUtc(Root));
    }

    /// <summary>A folder above the program is a link to a server, or Windows does not tell where the program is.</summary>
    [Theory]
    [InlineData(@"\\?\UNC\NAS\Kopie\StorageFerry\current\StorageFerry.exe")]
    [InlineData(@"\\?\U:\StorageFerry\current\StorageFerry.exe")]
    [InlineData(null)]
    public void ThroughALinkToAServer_ItCannotBeUpdated(string? realPath)
    {
        var program = Package(Root);
        _drives.Network("U", @"\\NAS\Kopie");
        var old = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(Root, old);

        Assert.Equal(UpdateObstacle.OnNetwork, ProgramFolder.Of(program, _drives, _ => realPath).Obstacle);
        Assert.Equal(old, Directory.GetLastWriteTimeUtc(Root));
    }

    [Fact]
    public void ThroughALinkToAnotherLocalFolder_ItCanBeUpdated()
    {
        var elsewhere = Path.Combine(_ws.Root, "jinde");
        Package(elsewhere);
        TempWorkspace.CreateJunction(Root, elsewhere);

        Assert.True(ProgramFolder.Of(Path.Combine(Root, "current", "StorageFerry.exe"), _drives).CanBeUpdated);
    }

    /// <summary>As in C:\Program Files: Velopack would write to the profile of the user and ask for an administrator.</summary>
    [Fact]
    public void WithoutTheRightToWrite_ItCannotBeUpdated()
    {
        var program = Package(Root);
        var directory = new DirectoryInfo(Root);
        var security = directory.GetAccessControl();
        var deny = new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.CreateFiles, AccessControlType.Deny);
        security.AddAccessRule(deny);
        directory.SetAccessControl(security);
        ProgramFolder folder;
        try
        {
            folder = ProgramFolder.Of(program, _drives);
        }
        finally
        {
            security.RemoveAccessRule(deny);
            directory.SetAccessControl(security);
        }

        Assert.Equal((UpdateObstacle.NotWritable, false, Root), (folder.Obstacle, folder.CanBeUpdated, folder.Root));
    }

    /// <summary>Uninstalling deletes all of the folder, so nothing in it is a place for data – wherever the application can be updated or not.</summary>
    [Fact]
    public void TheFolder_ContainsEverythingUnderIt()
    {
        var folder = ProgramFolder.Of(Package(Root), _drives);

        foreach (var inside in new[] { Root, Root + @"\", Root.ToUpperInvariant(), Path.Combine(Root, "data"), Path.Combine(Root, "current", "data"), Path.Combine(Root, "current", "..", "data") })
            Assert.True(folder.Contains(inside) && folder.AsNotWritable().Contains(inside), inside);
        foreach (var outside in new[] { _ws.Root, Root + "2", Path.Combine(_ws.Root, "data"), Path.Combine(Root, "..", "data") })
            Assert.False(folder.Contains(outside), outside);
        Assert.Equal(UpdateObstacle.NotWritable, folder.AsNotWritable().Obstacle);
    }
}
