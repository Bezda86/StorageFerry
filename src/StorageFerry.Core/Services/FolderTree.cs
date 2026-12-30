// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>
/// A file of a managed folder in its tree: the relative path ("SKLEP\Nabídka 2026-040.pdf"), the relative folder
/// ("SKLEP"; empty directly in the managed folder) and the entry of the listing with the size and the time.
/// </summary>
public sealed record TreeFile(string RelativePath, string RelativeFolder, FolderEntry Entry)
{
    public string Name => Entry.Name;
}

/// <summary>
/// All files of a managed folder on one side (the server, or the PC – in the temporary mode the NAS), read folder by
/// folder (docs/rozbor_m3b.md, 4.2): the relative paths without case, the subfolders, what was skipped (4.3) and the
/// links that were not followed. It only reads; every listing goes through the round of the check with its time limit.
/// </summary>
public sealed class FolderTree
{
    /// <summary>An invalid name is shortened to this length for the log.</summary>
    private const int MaxInvalidNameLength = 100;

    private readonly Dictionary<string, TreeFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FolderListing> _listings = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _folders = [];
    private readonly HashSet<string> _skipped = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _links = [];
    private readonly List<string> _invalidNames = [];

    private FolderTree(string root, bool missing)
    {
        Root = root;
        Missing = missing;
    }

    /// <summary>The managed folder on this side.</summary>
    public string Root { get; }

    /// <summary>The folder does not exist (on the PC before the first download); the tree is empty.</summary>
    public bool Missing { get; }

    /// <summary>The files by the relative path (case does not matter).</summary>
    public IReadOnlyDictionary<string, TreeFile> Files => _files;

    /// <summary>Relative paths of the subfolders that were listed, in the order of the walk.</summary>
    public IReadOnlyList<string> Folders => _folders;

    /// <summary>Relative paths of the skipped files and folders (what lies in a skipped folder is not looked at).</summary>
    public IReadOnlySet<string> Skipped => _skipped;

    /// <summary>Relative paths of the links that were not followed (they are among <see cref="Skipped"/> too).</summary>
    public IReadOnlyList<string> Links => _links;

    /// <summary>
    /// Full paths of the files and folders that were left out because their name is no valid name, for the log. They are
    /// not among <see cref="Skipped"/>: such a path says nothing about where the item lies.
    /// </summary>
    public IReadOnlyList<string> InvalidNames => _invalidNames;

    /// <summary>The file of the relative path, or null.</summary>
    public TreeFile? Find(string relativePath) => _files.GetValueOrDefault(relativePath);

    /// <summary>
    /// The skipped item on the way to a relative path – the file itself or a folder above it –, or null. A link there may
    /// lead out of the tree, so nothing may be written under it.
    /// </summary>
    public string? SkippedOnTheWayTo(string relativePath)
    {
        for (var path = relativePath; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
        {
            if (_skipped.TryGetValue(path, out var skipped))
                return skipped;
        }

        return null;
    }

    /// <summary>The listing of a folder of the tree (for the locks of its files), or null when it was not listed.</summary>
    public FolderListing? ListingOf(string relativeFolder) => _listings.GetValueOrDefault(relativeFolder);

    /// <summary>The full path of a relative path in this tree.</summary>
    public string FullPath(string relativePath) => relativePath.Length == 0 ? Root : Path.Combine(Root, relativePath);

    /// <summary>The empty tree of a folder that does not exist.</summary>
    public static FolderTree MissingFolder(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        return new FolderTree(root, missing: true);
    }

    /// <summary>
    /// Walks the tree from the root folder by folder: each folder is listed once through <paramref name="listAsync"/>
    /// (one read of the round with its limit); links and skipped folders are never entered. A listing that fails ends
    /// the walk with its exception – a half tree is never compared.
    /// </summary>
    public static async Task<FolderTree> ReadAsync(string root, Func<string, Task<FolderListing>> listAsync, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(listAsync);

        var tree = new FolderTree(root, missing: false);
        var pending = new Queue<string>();
        pending.Enqueue(string.Empty);
        while (pending.TryDequeue(out var relativeFolder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var listing = await listAsync(tree.FullPath(relativeFolder)).ConfigureAwait(false);
            tree._listings[relativeFolder] = listing;

            foreach (var file in listing.Files.Where(file => tree.HasValidName(relativeFolder, file)))
            {
                var relative = Join(relativeFolder, file.Name);
                if (FolderTreeFilter.SkipsFile(file))
                    tree.Skip(relative, file);
                else
                    tree._files.TryAdd(relative, new TreeFile(relative, relativeFolder, file));
            }

            foreach (var folder in listing.Subfolders.Where(folder => tree.HasValidName(relativeFolder, folder)))
            {
                var relative = Join(relativeFolder, folder.Name);
                if (FolderTreeFilter.SkipsFolder(folder))
                {
                    tree.Skip(relative, folder);
                    continue;
                }

                tree._folders.Add(relative);
                pending.Enqueue(relative);
            }
        }

        return tree;
    }

    /// <summary>
    /// The name is one of a file or a folder and not a path: with ".." or a separator in it the item would lie outside of
    /// this folder and the download would write there (docs/bezpecnost.md, finding 6). Windows does not list such names, a
    /// forged server may. A space at the end is dropped by Windows, which then opens another item or none; the log shows it
    /// as "␣" (docs/rozbor_m4c.md, 2.1).
    /// </summary>
    private bool HasValidName(string relativeFolder, FolderEntry entry)
    {
        var endsWithSpace = entry.Name.EndsWith(' ');
        if (PathRules.IsValidName(entry.Name) && !endsWithSpace)
            return true;

        _invalidNames.Add(Path.Join(FullPath(relativeFolder), ForeignText.Clean(entry.Name, MaxInvalidNameLength) + (endsWithSpace ? "␣" : string.Empty)));
        return false;
    }

    private void Skip(string relativePath, FolderEntry entry)
    {
        _skipped.Add(relativePath);
        if (entry.IsLink)
            _links.Add(relativePath);
    }

    private static string Join(string folder, string name) => folder.Length == 0 ? name : Path.Combine(folder, name);
}
