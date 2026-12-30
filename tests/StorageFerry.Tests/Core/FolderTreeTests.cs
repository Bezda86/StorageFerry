// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The tree of a managed folder (docs/rozbor_m3b.md, 4.2 and 4.3): folder by folder, what is skipped, links that are never
/// followed and long paths. The listings come from a <see cref="TempWorkspace"/> or from the test itself.
/// </summary>
public sealed class FolderTreeTests : IDisposable
{
    private static readonly DateTime Time = new(2026, 12, 8, 13, 10, 0, DateTimeKind.Utc);
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private static FolderEntry AFile(string name, FileAttributes attributes = FileAttributes.Archive) => new(name, 10, Time, attributes);

    private static FolderEntry AFolder(string name, FileAttributes attributes = FileAttributes.Directory) => new(name, 0, Time, attributes);

    // ---------- What is skipped (4.3) ----------

    [Theory]
    [InlineData("Thumbs.db")]
    [InlineData("THUMBS.DB")]
    [InlineData("ehthumbs.db")]
    [InlineData("ehthumbs_vista.db")]
    [InlineData("desktop.ini")]
    [InlineData(".DS_Store")]
    [InlineData("._Román A1.jpg")]
    [InlineData("~$Souhrn nabídek.xlsx")]
    [InlineData(".~lock.Souhrn nabídek.ods#")]
    [InlineData("lu1234.tmp")]
    [InlineData("~WRL0001.tmp")]
    [InlineData("Román A1.jpg.sf-0a1b2c3d.tmp")]
    [InlineData("Nabídka.pdf.part")]
    [InlineData("Nabídka.pdf.crdownload")]
    public void SkipsFile_ByName(string name) => Assert.True(FolderTreeFilter.SkipsFile(AFile(name)));

    [Theory]
    [InlineData("Román A1.jpg")]
    [InlineData("Nabídka 2026-040.pdf")]
    [InlineData("Souhrn nabídek.ods")]
    [InlineData(".gitignore")]
    [InlineData("tmp.txt")]
    [InlineData("Thumbs.db.bak")]
    [InlineData("Part.pdf")]
    public void KeepsFile_ByName(string name) => Assert.False(FolderTreeFilter.SkipsFile(AFile(name)));

    [Theory]
    [InlineData(FileAttributes.Hidden)]
    [InlineData(FileAttributes.System)]
    [InlineData(FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive)]
    [InlineData(FileAttributes.ReparsePoint)]
    public void SkipsFile_ByAttributes(FileAttributes attributes) => Assert.True(FolderTreeFilter.SkipsFile(AFile("Román A1.jpg", attributes)));

    [Theory]
    [InlineData(FileAttributes.ReadOnly)]
    [InlineData(FileAttributes.Archive)]
    [InlineData(FileAttributes.Normal)]
    public void KeepsFile_WithOtherAttributes(FileAttributes attributes) => Assert.False(FolderTreeFilter.SkipsFile(AFile("Román A1.jpg", attributes)));

    [Theory]
    [InlineData("$RECYCLE.BIN")]
    [InlineData("System Volume Information")]
    [InlineData(".recycle")]
    [InlineData("#recycle")]
    [InlineData("@eaDir")]
    [InlineData(".@__thumb")]
    [InlineData(".wdmc")]
    [InlineData(".AppleDouble")]
    [InlineData(".TemporaryItems")]
    [InlineData(".Trashes")]
    [InlineData(".Spotlight-V100")]
    [InlineData(".fseventsd")]
    [InlineData("Network Trash Folder")]
    [InlineData("Temporary Items")]
    [InlineData("@EADIR")]
    public void SkipsFolder_ByName(string name) => Assert.True(FolderTreeFilter.SkipsFolder(AFolder(name)));

    [Theory]
    [InlineData(FileAttributes.Directory | FileAttributes.Hidden)]
    [InlineData(FileAttributes.Directory | FileAttributes.System)]
    [InlineData(FileAttributes.Directory | FileAttributes.ReparsePoint)]
    public void SkipsFolder_ByAttributes(FileAttributes attributes) => Assert.True(FolderTreeFilter.SkipsFolder(AFolder("Sklep 2027", attributes)));

    [Theory]
    [InlineData("Sklep 2027")]
    [InlineData("recycle")]
    [InlineData("Pohádky")]
    [InlineData("Temporary")]
    public void KeepsFolder(string name) => Assert.False(FolderTreeFilter.SkipsFolder(AFolder(name)));

    // ---------- The walk (4.2) ----------

    [Fact]
    public async Task Read_WalksFolderByFolderWithRelativePaths()
    {
        var root = Path.Combine(_ws.Server, "Nabídky");
        TempWorkspace.WriteFile(Path.Combine(root, "Souhrn nabídek.ods"), "souhrn");
        TempWorkspace.WriteFile(Path.Combine(root, "Pohádky", "Nabídka 2026-031.pdf"), "031");
        TempWorkspace.WriteFile(Path.Combine(root, "SKLEP", "2027", "Nabídka 2027-001.pdf"), "2027-001");
        Directory.CreateDirectory(Path.Combine(root, "Prázdná"));
        var listed = new List<string>();
        var reader = new FileSystemCheckReader();

        var tree = await FolderTree.ReadAsync(root, folder =>
        {
            listed.Add(Path.GetRelativePath(root, folder));
            return Task.FromResult(reader.ListDirectory(folder));
        }, TestContext.Current.CancellationToken);

        Assert.False(tree.Missing);
        Assert.Equal(
            ["Pohádky\\Nabídka 2026-031.pdf", "SKLEP\\2027\\Nabídka 2027-001.pdf", "Souhrn nabídek.ods"],
            tree.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["Pohádky", "Prázdná", "SKLEP", "SKLEP\\2027"], tree.Folders.Order(StringComparer.Ordinal));
        Assert.Equal(".", listed[0]);
        Assert.Equal(5, listed.Count);
        Assert.Equal(listed.Count, listed.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var file = tree.Find("sklep\\2027\\nabídka 2027-001.pdf");
        Assert.NotNull(file);
        Assert.Equal("SKLEP\\2027", file.RelativeFolder);
        Assert.Equal("Nabídka 2027-001.pdf", file.Name);
        Assert.Equal(8, file.Entry.Length);
        Assert.NotNull(tree.ListingOf("SKLEP\\2027")?.Find("Nabídka 2027-001.pdf"));
        Assert.Empty(tree.Skipped);
    }

    [Fact]
    public async Task Read_SkipsHiddenSystemAndTemporaryEntriesAndDoesNotEnterSkippedFolders()
    {
        var root = Path.Combine(_ws.Pc, "Originals");
        TempWorkspace.WriteFile(Path.Combine(root, "Román A1.jpg"), "A1");
        TempWorkspace.WriteFile(Path.Combine(root, "Thumbs.db"), "náhledy");
        File.SetAttributes(Path.Combine(root, "Thumbs.db"), FileAttributes.Hidden | FileAttributes.System);
        TempWorkspace.WriteFile(Path.Combine(root, "desktop.ini"), "[.ShellClassInfo]");
        TempWorkspace.WriteFile(Path.Combine(root, "Román A1.jpg.sf-0a1b2c3d.tmp"), "rozepsaný");
        TempWorkspace.WriteFile(Path.Combine(root, "Skrytý.jpg"), "skrytý");
        File.SetAttributes(Path.Combine(root, "Skrytý.jpg"), FileAttributes.Hidden);
        TempWorkspace.WriteFile(Path.Combine(root, "@eaDir", "Román A1.jpg", "SYNOFILE_THUMB_M.jpg"), "náhled NAS");
        TempWorkspace.WriteFile(Path.Combine(root, "Sklep 2027", "Román D1.jpg"), "D1");
        var reader = new FileSystemCheckReader();
        var listed = new List<string>();

        var tree = await FolderTree.ReadAsync(root, folder =>
        {
            listed.Add(folder);
            return Task.FromResult(reader.ListDirectory(folder));
        }, TestContext.Current.CancellationToken);

        Assert.Equal(["Román A1.jpg", "Sklep 2027\\Román D1.jpg"], tree.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["@eaDir", "Román A1.jpg.sf-0a1b2c3d.tmp", "Skrytý.jpg", "Thumbs.db", "desktop.ini"], tree.Skipped.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(listed, folder => folder.Contains("@eaDir", StringComparison.Ordinal));
        Assert.Empty(tree.Links);
    }

    [Fact]
    public async Task Read_NeverFollowsALink()
    {
        // The listing of the test: a junction to the folder itself would lead into a circle.
        var root = Path.Combine(_ws.Pc, "Originals");
        var listings = new Dictionary<string, FolderListing>(StringComparer.OrdinalIgnoreCase)
        {
            [root] = new(root,
                [AFile("Román A1.jpg"), AFile("Zkratka.jpg", FileAttributes.Archive | FileAttributes.ReparsePoint)],
                [AFolder("Kruh", FileAttributes.Directory | FileAttributes.ReparsePoint), AFolder("Sklep 2027")]),
            [Path.Combine(root, "Sklep 2027")] = new(Path.Combine(root, "Sklep 2027"), [AFile("Román D1.jpg")]),
        };
        var listed = new List<string>();

        var tree = await FolderTree.ReadAsync(root, folder =>
        {
            listed.Add(folder);
            return Task.FromResult(listings[folder]);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(["Román A1.jpg", "Sklep 2027\\Román D1.jpg"], tree.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["Kruh", "Zkratka.jpg"], tree.Links.Order(StringComparer.Ordinal));
        Assert.Equal(["Kruh", "Zkratka.jpg"], tree.Skipped.Order(StringComparer.Ordinal));
        Assert.Equal([root, Path.Combine(root, "Sklep 2027")], listed);
    }

    /// <summary>
    /// A name with ".." or a separator leads out of the folder; only a forged server lists one (docs/bezpecnost.md, finding
    /// 6). Nothing of it is taken over, a folder of such a name is not even listed, and the log gets it in a readable form.
    /// </summary>
    [Theory]
    [InlineData(@"..\Pracovní\Ceník.ods", @"..\Pracovní\Ceník.ods")]
    [InlineData("../Pracovní/Ceník.ods", "../Pracovní/Ceník.ods")]
    [InlineData(@"Sklep 2027\Román D1.jpg", @"Sklep 2027\Román D1.jpg")]
    [InlineData(@"C:\Windows\explorer.exe", @"C:\Windows\explorer.exe")]
    [InlineData("Román.jpg:skrytý.exe", "Román.jpg:skrytý.exe")]
    [InlineData("Román\n2026-12-24 10:00:00 OK.jpg", "Román2026-12-24 10:00:00 OK.jpg")]
    [InlineData("..", "..")]
    [InlineData(".. ", "..␣")]
    [InlineData("faktura.exe ", "faktura.exe␣")]
    [InlineData("Román A1.jpg ", "Román A1.jpg␣")]
    [InlineData(".", ".")]
    [InlineData("tečka.", "tečka.")]
    [InlineData("", "")]
    public async Task Read_LeavesOutWhatHasNoValidName(string name, string shown)
    {
        var root = Path.Combine(_ws.Server, "Originals");
        var sub = Path.Combine(root, "Sklep 2027");
        var listings = new Dictionary<string, FolderListing>(StringComparer.OrdinalIgnoreCase)
        {
            [root] = new(root, [AFile("Román A1.jpg"), AFile(name)], [AFolder("Sklep 2027")]),
            [sub] = new(sub, [AFile("Román D1.jpg")], [AFolder(name)]),
        };

        var listed = new List<string>();

        var tree = await FolderTree.ReadAsync(root, folder =>
        {
            // A folder with an empty name would be the same folder again, without an end.
            listed.Add(folder);
            Assert.True(listed.Count <= listings.Count, folder);
            return Task.FromResult(listings[folder]);
        }, TestContext.Current.CancellationToken);

        Assert.Equal([root, sub], listed);
        Assert.Equal(["Román A1.jpg", "Sklep 2027\\Román D1.jpg"], tree.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["Sklep 2027"], tree.Folders);
        Assert.Empty(tree.Skipped);
        Assert.Equal([Path.Join(root, shown), Path.Join(sub, shown)], tree.InvalidNames);
    }

    [Fact]
    public async Task Read_AListingThatFails_EndsTheWalk()
    {
        var root = Path.Combine(_ws.Server, "Originals");
        var listings = new Dictionary<string, FolderListing>(StringComparer.OrdinalIgnoreCase)
        {
            [root] = new(root, [AFile("Román A1.jpg")], [AFolder("Zamčená")]),
        };

        var error = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => FolderTree.ReadAsync(root, folder =>
            listings.TryGetValue(folder, out var listing) ? Task.FromResult(listing) : throw new UnauthorizedAccessException("Přístup odepřen."),
            TestContext.Current.CancellationToken));

        Assert.Equal("Přístup odepřen.", error.Message);
    }

    [Fact]
    public async Task Read_LongPathsWork()
    {
        // Deeper than 260 characters, as a tree on the NAS can be (FileOps.ExtendedPath).
        var root = Path.Combine(_ws.Pc, "Originals");
        var deep = root;
        for (var level = 0; level < 8; level++)
            deep = Path.Combine(deep, $"Podsložka s dlouhým názvem číslo {level}");
        var file = Path.Combine(deep, "Román A1 s dlouhým názvem souboru.jpg");
        Directory.CreateDirectory(FileOps.ExtendedPath(deep));
        File.WriteAllText(FileOps.ExtendedPath(file), "A1");
        Assert.True(file.Length > 300);
        var reader = new FileSystemCheckReader();

        var tree = await FolderTree.ReadAsync(root, folder => Task.FromResult(reader.ListDirectory(folder)), TestContext.Current.CancellationToken);

        var found = Assert.Single(tree.Files.Values);
        Assert.Equal(Path.GetRelativePath(root, file), found.RelativePath);
        Assert.Equal(2, found.Entry.Length);
        Assert.Equal(8, tree.Folders.Count);
    }

    [Fact]
    public void MissingFolder_IsEmpty()
    {
        var tree = FolderTree.MissingFolder(Path.Combine(_ws.Pc, "Originals"));

        Assert.True(tree.Missing);
        Assert.Empty(tree.Files);
        Assert.Empty(tree.Folders);
        Assert.Null(tree.Find("Román A1.jpg"));
    }

    [Fact]
    public void ListDirectory_HasFilesAndSubfoldersAlsoHidden()
    {
        var root = Path.Combine(_ws.Server, "Originals");
        TempWorkspace.WriteFile(Path.Combine(root, "Román A1.jpg"), "A1");
        TempWorkspace.WriteFile(Path.Combine(root, "Thumbs.db"), "náhledy");
        File.SetAttributes(Path.Combine(root, "Thumbs.db"), FileAttributes.Hidden | FileAttributes.System);
        Directory.CreateDirectory(Path.Combine(root, "Sklep 2027"));
        var hidden = Directory.CreateDirectory(Path.Combine(root, "@eaDir"));
        hidden.Attributes |= FileAttributes.Hidden;

        var listing = new FileSystemCheckReader().ListDirectory(root);

        Assert.Equal(["Román A1.jpg", "Thumbs.db"], listing.Files.Select(file => file.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["@eaDir", "Sklep 2027"], listing.Subfolders.Select(folder => folder.Name).Order(StringComparer.Ordinal));
        Assert.True(listing.Find("Thumbs.db")!.IsHiddenOrSystem);
        Assert.True(listing.Subfolders.Single(folder => folder.Name == "@eaDir").IsHiddenOrSystem);
    }

    [Fact]
    public void ListDirectory_FolderThatDoesNotExist_Throws() =>
        Assert.ThrowsAny<IOException>(() => new FileSystemCheckReader().ListDirectory(Path.Combine(_ws.Server, "Nic")));
}
