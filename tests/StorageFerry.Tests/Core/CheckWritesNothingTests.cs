// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// M2 only reads (docs/rozbor_m2.md, 10): neither the check after the start, nor Check server, nor the probes of
/// Open both folders write, create or change anything on the server, in the working folders or on the NAS – since M3b
/// with the managed folders too, and state.json stays as it was (docs/rozbor_m3b.md, 18).
/// </summary>
public sealed class CheckWritesNothingTests : IDisposable
{
    private const string Seznam = "Seznam.ods";
    private const string Karty = "Evidence klíčů.xlsx";
    private const string Zaznam = "Seznam - záznam změn.txt";
    private readonly CheckFixture _fx = new(Seznam, Karty, Zaznam);

    public CheckWritesNothingTests()
    {
        // Every status and every reading at once: documents with a Subject, copies changed on both sides, locks of
        // LibreOffice and Office on the server, in Working and in Current, unmanaged, hidden and temporary files,
        // a group whose working folders do not exist yet and a group whose main folder is missing.
        File.Delete(_fx.ServerFile(Seznam));
        DocumentInfoReaderTests.CreateDocument(_fx.ServerFile(Seznam), "2.4");
        File.Delete(_fx.ServerFile(Karty));
        DocumentInfoReaderTests.CreateDocument(_fx.ServerFile(Karty), "1.0");
        foreach (var name in new[] { Seznam, Karty, Zaznam })
            _fx.Download(name);

        TempWorkspace.WriteFile(_fx.WorkingFile(Zaznam), "záznam z PC", DateTime.UtcNow);
        TempWorkspace.WriteFile(_fx.ServerFile(Zaznam), "záznam kolegy", DateTime.UtcNow.AddMinutes(-3));
        TempWorkspace.WriteFile(_fx.CurrentFile(Karty), "omylem v Aktuální", DateTime.UtcNow);
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Seznam), "Kája Novák", "PC-SKLEP");
        TempWorkspace.CreateLibreOfficeLock(_fx.WorkingFile(Seznam), "Karel", Environment.MachineName);
        TempWorkspace.CreateOfficeOwnerFile(_fx.ServerFile(Karty), "Kája Dvořáček");
        TempWorkspace.CreateOfficeOwnerFile(_fx.CurrentFile(Karty), "Kája Dvořáček");
        TempWorkspace.WriteFile(_fx.WorkingFile("Seznam (1).ods"), "kopie");
        TempWorkspace.WriteFile(_fx.WorkingFile("lu1234.tmp"), "dočasný");
        TempWorkspace.WriteFile(_fx.CurrentFile("desktop.ini"), "[.ShellClassInfo]");
        File.SetAttributes(_fx.CurrentFile("desktop.ini"), FileAttributes.Hidden | FileAttributes.System);

        var withoutWorkingFolders = _fx.Ws.CreateGroup("Kancelář", false, "Nabídky.ods");
        var withoutMainFolder = _fx.Ws.CreateGroup("Archiv štítků", false, "Štítek.lbx");
        Directory.Delete(withoutMainFolder.ServerRoot, recursive: true);
        _fx.Settings.Groups.Add(withoutWorkingFolders);
        _fx.Settings.Groups.Add(withoutMainFolder);

        // Managed folders (docs/rozbor_m3b.md, 18): every state of a file, locks on both sides, skipped entries, a folder
        // missing on the PC, a folder missing on the server and a managed folder of a group without its main folder.
        var pictures = new ManagedFolder { Name = "Originals" };
        _fx.Group.ManagedFolders.Add(pictures);
        var server = Path.Combine(_fx.Group.ServerRoot, "Originals");
        var pc = Path.Combine(_fx.Group.PcRoot, "Originals");
        var earlier = DateTime.UtcNow.AddHours(-3);
        foreach (var name in new[] { "Román A1.jpg", "Román A2.jpg", "Román A3.jpg", "Román C1.jpg", "Román C2.jpg", Path.Combine("Sklep 2027", "Román D1.jpg") })
        {
            TempWorkspace.WriteFile(Path.Combine(server, name), "v1 " + name, earlier);
            Baselines.DownloadFolderFile(_fx.Group, pictures, name, _fx.State);
        }
        TempWorkspace.WriteFile(Path.Combine(server, "Román A2.jpg"), "v2 ze serveru", DateTime.UtcNow);
        TempWorkspace.WriteFile(Path.Combine(pc, "Román A3.jpg"), "v2 z PC", DateTime.UtcNow);
        File.Delete(Path.Combine(server, "Román C1.jpg"));
        File.Delete(Path.Combine(pc, "Román C2.jpg"));
        TempWorkspace.WriteFile(Path.Combine(server, "Román B1.jpg"), "jen na serveru", earlier);
        TempWorkspace.WriteFile(Path.Combine(server, "Nová", "Román N1.jpg"), "nová podsložka na serveru", earlier);
        TempWorkspace.WriteFile(Path.Combine(pc, "Román B2.jpg"), "jen na PC", earlier);
        TempWorkspace.WriteFile(Path.Combine(server, "Román E3.jpg"), "ze serveru", earlier);
        TempWorkspace.WriteFile(Path.Combine(pc, "Román E3.jpg"), "jiný obsah z PC", earlier);
        TempWorkspace.CreateLibreOfficeLock(Path.Combine(server, "Román A1.jpg"), "Jana Dvořáková", "PC-SKLEP");
        TempWorkspace.CreateOfficeOwnerFile(Path.Combine(pc, "Román A3.jpg"), "Kája Dvořáček");
        TempWorkspace.WriteFile(Path.Combine(pc, "Thumbs.db"), "náhledy");
        File.SetAttributes(Path.Combine(pc, "Thumbs.db"), FileAttributes.Hidden | FileAttributes.System);
        TempWorkspace.WriteFile(Path.Combine(pc, "Román A1.jpg.sf-0a1b2c3d.tmp"), "rozepsaný", DateTime.UtcNow.AddHours(-2));

        _fx.Group.ManagedFolders.Add(new ManagedFolder { Name = "Labels" });
        TempWorkspace.WriteFile(Path.Combine(_fx.Group.ServerRoot, "Labels", "Ikona.png"), "ikona", earlier);
        _fx.Group.ManagedFolders.Add(new ManagedFolder { Name = "Fotky" });
        withoutMainFolder.ManagedFolders.Add(new ManagedFolder { Name = "Štítky" });
        withoutWorkingFolders.ManagedFolders.Add(new ManagedFolder { Name = "Podklady" });
        TempWorkspace.WriteFile(Path.Combine(withoutWorkingFolders.ServerRoot, "Podklady", "Podklad.pdf"), "podklad", earlier);
    }

    public void Dispose() => _fx.Dispose();

    private string[] Folders => [_fx.Ws.Server, _fx.Ws.Pc, _fx.Ws.Nas];

    private async Task RunEverythingAsync()
    {
        var service = _fx.Service();
        var token = TestContext.Current.CancellationToken;
        var folders = FolderCheckItem.ManagedFolders(_fx.Settings);

        await service.CheckLocalAsync(_fx.Items, _fx.State, cancellationToken: token);
        await service.CheckAsync(_fx.Items, _fx.State, cancellationToken: token);
        await service.CheckAsync(_fx.Items, _fx.State, cancellationToken: token);
        await service.CheckLocalAsync(_fx.Items, folders, _fx.State, cancellationToken: token);
        await service.CheckAsync(_fx.Items, folders, _fx.State, cancellationToken: token);
        await service.CheckAsync(_fx.Items, folders, _fx.State, cancellationToken: token);
        foreach (var item in _fx.Items)
        {
            await service.ProbeForOpeningAsync(item.ServerFolder!, item.ServerFile!);
            await service.ProbeForOpeningAsync(item.WorkingFolder!, item.WorkingFile!);
        }
        foreach (var folder in folders.Where(folder => folder.HasValidPaths))
        {
            await service.ProbeFolderForOpeningAsync(folder.ServerFolder!);
            await service.ProbeFolderForOpeningAsync(folder.PcFolder!);
        }
    }

    [Fact]
    public async Task Check_ChangesNoFileAndCreatesNoFolder()
    {
        var before = _fx.Ws.DetailedSnapshot(Folders);
        var state = System.Text.Json.JsonSerializer.Serialize(_fx.State);

        await RunEverythingAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(Folders));
        Assert.Equal(state, System.Text.Json.JsonSerializer.Serialize(_fx.State));
        Assert.False(Directory.Exists(Path.Combine(_fx.Ws.Pc, "Kancelář")));
        Assert.False(Directory.Exists(Path.Combine(_fx.Ws.Server, "Archiv štítků")));
        Assert.False(Directory.Exists(Path.Combine(_fx.Group.ServerRoot, "Fotky")));
        Assert.False(Directory.Exists(Path.Combine(_fx.Group.PcRoot, "Fotky")));
        Assert.False(Directory.Exists(Path.Combine(_fx.Group.PcRoot, "Labels")));
        Assert.False(Directory.Exists(Path.Combine(_fx.Group.PcRoot, "Originals", "Nová")));
    }

    [Fact]
    public async Task Check_CausesNoChangeInTheFolders()
    {
        // Catches even a write that is undone afterwards, which the snapshot would miss.
        var changes = await WatchAsync(RunEverythingAsync);

        Assert.True(changes.Count == 0, string.Join(Environment.NewLine, changes.Select(change => change.Replace(_fx.Ws.Root, "…", StringComparison.OrdinalIgnoreCase))));
    }

    [Fact]
    public async Task Watching_SeesAWriteAndAFolder()
    {
        var changes = await WatchAsync(() =>
        {
            File.AppendAllText(_fx.WorkingFile(Seznam), "zápis");
            Directory.CreateDirectory(Path.Combine(_fx.WorkingFolder, "Nová"));
            return Task.CompletedTask;
        });

        Assert.Contains(changes, change => change.StartsWith("changed", StringComparison.Ordinal) && change.EndsWith(Seznam, StringComparison.Ordinal));
        Assert.Contains(changes, change => change.StartsWith("created", StringComparison.Ordinal) && change.EndsWith("Nová", StringComparison.Ordinal));
    }

    private async Task<List<string>> WatchAsync(Func<Task> action)
    {
        var changes = new ConcurrentQueue<string>();
        using var watcher = new FileSystemWatcher(_fx.Ws.Root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Attributes | NotifyFilters.Size
                | NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Security,
        };
        // A folder that was listed or probed reports "changed": NTFS writes its metadata into the parent folder when it
        // is closed (checked 30 November 2026). That is the file system, not the application – any change of a file,
        // and any created, deleted or renamed file or folder, still counts.
        watcher.Changed += (_, e) =>
        {
            if (!Directory.Exists(e.FullPath))
                changes.Enqueue($"changed {e.FullPath}");
        };
        watcher.Created += (_, e) => changes.Enqueue($"created {e.FullPath}");
        watcher.Deleted += (_, e) => changes.Enqueue($"deleted {e.FullPath}");
        watcher.Renamed += (_, e) => changes.Enqueue($"renamed {e.OldFullPath} → {e.FullPath}");
        watcher.EnableRaisingEvents = true;

        await action();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        return [.. changes];
    }

    /// <summary>Files of the check in Core: they only read, and they read content only through FileOps.OpenShared.</summary>
    public static TheoryData<string> FilesOfTheCheck => new()
    {
        "Services/ServerSyncService.cs",
        "Services/ServerSyncService.Check.cs",
        "Services/CheckReader.cs",
        "Services/CheckItem.cs",
        "Services/FolderListing.cs",
        "Services/LockDetector.cs",
        "Services/DocumentInfoReader.cs",
        "Services/ReachabilityCache.cs",
        "Services/ProcessList.cs",
        "Services/ReadMemory.cs",
        "Services/ServerSyncService.Folders.cs",
        "Services/FolderTree.cs",
        "Services/FolderTreeFilter.cs",
        "Services/FolderComparer.cs",
        "Services/FolderCheckItem.cs",
        "Models/LockInfo.cs",
        "Models/FileCheckResult.cs",
        "Models/FolderCheckResult.cs",
    };

    private static readonly string[] Writes =
    [
        "File.Copy", "File.Move", "File.Delete", "File.Replace", "File.Create", "File.Write", "File.AppendAll", "File.Set",
        "File.Encrypt", "File.Decrypt", "Directory.Create", "Directory.Delete", "Directory.Move", "Directory.Set",
        "FileMode.Create", "FileMode.OpenOrCreate", "FileMode.Append", "FileMode.Truncate", "FileAccess.Write", "FileAccess.ReadWrite",
        ".MoveTo(", ".CopyTo(", ".Delete(", "CreateSubdirectory", "SetLastWriteTime", "SetCreationTime", "SetLastAccessTime", "SetAttributes",
        "StreamWriter", "WriteAllText", "WriteAllBytes",
    ];

    private static readonly string[] ReadsPastOpenShared = ["new FileStream(", "File.Open", "File.ReadAll", "OpenText("];

    [Theory]
    [MemberData(nameof(FilesOfTheCheck))]
    public void SourceOfTheCheck_HasNoWrite(string file)
    {
        var source = File.ReadAllText(Path.Combine(Repository.Root, "src", "StorageFerry.Core", file));

        var found = Writes.Concat(ReadsPastOpenShared).Where(call => source.Contains(call, StringComparison.Ordinal)).ToList();

        Assert.True(found.Count == 0, $"{file} contains: {string.Join(", ", found)}");
    }
}
