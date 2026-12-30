// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The files of the managed folders that are never transferred (CLAUDE.md, rule 11; docs/rozbor_m4c.md, 2 and 7) in the
/// check, the download, the upload and the synchronization to the NAS: left out with a reason, nothing of them is deleted
/// on the other side, neither the status of the folder nor "not copied" changes, and the writers refuse them by
/// themselves. The programs are only texts with the end of a program; all in a TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class NotTransferredTests : IDisposable
{
    private const string Tool = "nastroj.exe";
    private const string Hidden = "Výkres\u202Efdp.txt";
    private const string InFolder = "Sklep\u2067\\Román.jpg";
    private const string Script = "spustit.cmd";
    private const string Photo = "Román A1.jpg";

    private readonly FolderFixture _fx = new("Programy");

    public void Dispose() => _fx.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DateTime Recently => DateTime.UtcNow.AddMinutes(-5);

    private WriteSettings Settings => new(TimeSpan.FromSeconds(5), 3, TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(5), new FileSystemFreshReader(), null, _fx.Log);

    /// <summary>A file of both sides from the time before the rule, with its baseline.</summary>
    private void TransferredEarlier(string relativePath) => _fx.Synced(relativePath, "původní");

    // ------------------------------------------------------------------ The check

    [Fact]
    public async Task Check_ShowsThemWithTheReason_AndTheStatusOfTheFolderStays()
    {
        _fx.Synced(Photo, "A1");
        _fx.OnServer(Tool, "text");
        _fx.OnServer(Hidden, "text");
        _fx.OnServer(InFolder, "text");
        _fx.OnPc(Script, "text");
        TransferredEarlier("starý.bat");
        _fx.OnPc("starý.bat", "upravený na PC", Recently);
        TransferredEarlier("smazaný.vbs");
        File.Delete(_fx.PcFile("smazaný.vbs"));
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(Tool), "Jana Nováková", "KANC-02");
        using var reader = new HangingCheckReader();

        var result = await _fx.CheckAsync(_fx.Service(reader));

        Assert.Equal(ManagedFolderState.Unchanged, result.State);
        var expected = new Dictionary<string, FolderFileState>
        {
            [Tool] = FolderFileState.NewOnServer,
            [Hidden] = FolderFileState.NewOnServer,
            [InFolder] = FolderFileState.NewOnServer,
            [Script] = FolderFileState.NewOnPc,
            ["starý.bat"] = FolderFileState.ChangedOnPc,
            ["smazaný.vbs"] = FolderFileState.DeletedOnPc,
        };
        var found = result.Files.Where(file => file.State == FolderFileState.NotTransferred).ToDictionary(file => file.RelativePath);
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(result.NotTransferred.Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
        Assert.All(found.Values, file => Assert.Equal((expected[file.RelativePath], TransferRules.ReasonOf(file.RelativePath), FileStatusKind.Neutral), (file.Comparison, file.Detail, file.Kind)));
        Assert.Equal(FolderFileState.Unchanged, result.Files.Single(file => file.RelativePath == Photo).State);

        // Neither the content nor the lock of a file that is not transferred is read.
        Assert.Equal(0, reader.Hashes);
        Assert.Empty(reader.Locks);
    }

    [Fact]
    public async Task CheckOnThePcOnly_ShowsThemToo_AndTheFolderIsNotModified()
    {
        _fx.Synced(Photo, "A1");
        _fx.OnPc(Script, "text");
        TransferredEarlier("starý.bat");
        _fx.OnPc("starý.bat", "upravený na PC", Recently);
        using var reader = new HangingCheckReader();

        var result = await _fx.CheckLocalAsync(_fx.Service(reader));

        Assert.Equal(ManagedFolderState.NotChecked, result.State);
        Assert.Equal([Script, "starý.bat"], result.NotTransferred);
        Assert.All(result.Files.Where(file => file.RelativePath != Photo), file => Assert.Equal((FolderFileState.NotTransferred, TransferRules.ReasonOf(file.RelativePath)), (file.State, file.Detail)));
        Assert.Equal(0, reader.Hashes);
    }

    // ------------------------------------------------------------------ The download

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Download_LeavesThemOut_WhateverIsChosen(bool temporaryMode)
    {
        if (temporaryMode)
            _fx.UseTemporaryMode();
        _fx.OnServer(Photo, "A1");
        _fx.OnServer(Tool, "text");
        _fx.OnServer(Hidden, "text");
        _fx.OnServer(InFolder, "text");
        TransferredEarlier("starý.bat");
        _fx.OnServer("starý.bat", "upravený na serveru", Recently);
        TransferredEarlier("smazaný.vbs");
        File.Delete(_fx.PcFile("smazaný.vbs"));
        TransferredEarlier("smazaný na serveru.reg");
        File.Delete(_fx.ServerFile("smazaný na serveru.reg"));
        TransferredEarlier("stejný.url");
        _fx.OnPc(Script, "text");

        var plan = await _fx.PlanDownloadAsync();

        var blocked = plan.Files.Where(file => file.Action == FolderDownloadAction.Blocked).ToList();
        Assert.Equal(new[] { Tool, Hidden, InFolder, "starý.bat", "smazaný.vbs" }.Order(StringComparer.Ordinal), blocked.Select(file => file.RelativePath).Order(StringComparer.Ordinal));
        Assert.All(blocked, file => Assert.Equal((true, TransferRules.ReasonOf(file.RelativePath)), (file.NotTransferred, file.Blocked)));
        Assert.Equal(Photo, Assert.Single(plan.Files.Except(blocked)).RelativePath);
        Assert.Equal(0, plan.DeletedOnServer);

        var summary = await _fx.DownloadAsync(choose: _ => true);

        Assert.Equal((1, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(
            new[] { Photo, "starý.bat", "smazaný na serveru.reg", "stejný.url", Script }.Order(StringComparer.Ordinal),
            Directory.GetFiles(_fx.PcFolder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(_fx.PcFolder, path)).Order(StringComparer.Ordinal));
        Assert.Equal("původní", File.ReadAllText(_fx.PcFile("starý.bat")));
        Assert.False(Directory.Exists(_fx.PcFile("Sklep\u2067")));
        Assert.Null(_fx.State.FindFolder(_fx.Folder.Id)!.Find(Tool));
        Assert.DoesNotContain(_fx.Messages, message => message.Contains(Tool, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Download_OfAFolderWithOnlyThem_HasNothingToDo()
    {
        _fx.OnServer(Tool, "text");

        var plan = await _fx.PlanDownloadAsync();

        Assert.True(plan.CanDownload);
        Assert.False(plan.HasWork);
    }

    // ------------------------------------------------------------------ The upload

    [Fact]
    public async Task Upload_LeavesThemOut_WhateverIsChosen()
    {
        _fx.OnPc(Photo, "A1");
        _fx.OnPc(Script, "text");
        _fx.OnPc(Hidden, "text");
        _fx.OnPc(InFolder, "text");
        TransferredEarlier("starý.bat");
        _fx.OnPc("starý.bat", "upravený na PC", Recently);
        TransferredEarlier("smazaný na serveru.reg");
        File.Delete(_fx.ServerFile("smazaný na serveru.reg"));
        TransferredEarlier("smazaný.vbs");
        File.Delete(_fx.PcFile("smazaný.vbs"));
        _fx.OnServer(Tool, "text");

        var plan = Assert.IsType<FolderUploadItem>(await _fx.PlanUploadAsync());

        var blocked = plan.Files.Where(file => file.Action == FolderUploadAction.Blocked).ToList();
        Assert.Equal(new[] { Script, Hidden, InFolder, "starý.bat", "smazaný na serveru.reg" }.Order(StringComparer.Ordinal), blocked.Select(file => file.RelativePath).Order(StringComparer.Ordinal));
        Assert.All(blocked, file => Assert.Equal((true, TransferRules.ReasonOf(file.RelativePath)), (file.NotTransferred, file.Blocked)));
        Assert.Equal(0, plan.DeletedOnPc);

        var summary = await _fx.UploadAsync(choose: _ => true);

        Assert.Equal((1, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal(
            new[] { Photo, "starý.bat", "smazaný.vbs", Tool }.Order(StringComparer.Ordinal),
            Directory.GetFiles(_fx.ServerFolder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(_fx.ServerFolder, path)).Order(StringComparer.Ordinal));
        Assert.Equal("původní", File.ReadAllText(_fx.ServerFile("starý.bat")));
        Assert.DoesNotContain(_fx.Messages, message => message.Contains(Script, StringComparison.Ordinal));
    }

    /// <summary>They would open the window with every upload for ever; when something else opens it, they are in it with their reason.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upload_DoesNotOpenTheWindowOnlyBecauseOfThem(bool folderIsLink)
    {
        _fx.Synced(Photo, "A1");
        _fx.OnPc(Script, "text");
        if (folderIsLink)
            _fx.Ws.MoveElsewhereAndLink(_fx.ServerFolder);

        var plan = await _fx.PrepareUploadAsync();

        Assert.True(plan.IsEmpty);
        var folder = Assert.Single(plan.Folders);
        Assert.Null(folder.Blocked);
        Assert.Equal([(Script, TransferRules.ReasonOf(Script))], folder.Files.Select(file => (file.RelativePath, file.Blocked)));

        _fx.OnPc("nová.jpg", "nová");
        plan = await _fx.PrepareUploadAsync();
        Assert.False(plan.IsEmpty);
        Assert.Equal(folderIsLink ? 0 : 2, Assert.Single(plan.Folders).Files.Count);
    }

    /// <summary>A file that cannot be uploaded for another reason opens the window even alone: the user can do something about it.</summary>
    [Fact]
    public async Task Upload_AFileThatCannotBeUploadedForAnotherReason_OpensTheWindow()
    {
        _fx.Synced(Photo, "A1");
        _fx.OnServer(Photo, "kolega", DateTime.UtcNow.AddMinutes(-10));
        _fx.OnPc(Photo, "moje úprava", DateTime.UtcNow.AddMinutes(-5));
        _fx.OnPc(Script, "text");

        var plan = await _fx.PrepareUploadAsync();

        Assert.False(plan.IsEmpty);
        var folder = Assert.Single(plan.Folders);
        Assert.False(folder.HasWork);
        Assert.Equal([(Photo, true, false), (Script, false, true)], folder.Files.Select(file => (file.RelativePath, file.IsConflict, file.NotTransferred)));
    }

    // ------------------------------------------------------------------ The writers

    /// <summary>Whatever the operation asks for: the writer refuses the file, the rename onto it and a folder for it.</summary>
    [Fact]
    public async Task TheWriterOfTheWorkingFolders_RefusesThem()
    {
        var writer = new WorkingWriter(Assert.Single(_fx.Folders), _fx.Log, Settings);

        await RefusesAsync(writer, _fx.PcFolder);
    }

    [Fact]
    public async Task TheWriterOfTheNas_RefusesThem()
    {
        using var nas = new NasFixture();
        nas.AddFolder();
        var writer = new NasWriter(Assert.Single(NasGroup.Of(nas.Settings)), 2026, nas.Log, Settings);

        await RefusesAsync(writer, nas.Nas("Originals"));
    }

    private async Task RefusesAsync(RootedWriter writer, string folder)
    {
        var source = _fx.OnServer(Photo, "A1");
        await writer.CreateFoldersAsync(folder, _ => { }, Token);
        foreach (var name in new[] { Tool, Hidden })
        {
            var error = await Assert.ThrowsAsync<NotTransferredException>(() => writer.WriteTempAsync(source, Path.Combine(folder, name), FolderFixture.Earlier, Token));
            Assert.Equal(TransferRules.ReasonOf(name), error.Message);
        }

        var temporary = await writer.WriteTempAsync(source, Path.Combine(folder, Photo), FolderFixture.Earlier, Token);
        await Assert.ThrowsAsync<NotTransferredException>(() => writer.CommitAsync(temporary, Path.Combine(folder, Tool), overwrite: false, Token));
        writer.Discard(temporary);

        await Assert.ThrowsAsync<NotTransferredException>(() => writer.CreateFoldersAsync(Path.Combine(folder, "Sklep\u2067"), _ => { }, Token));
        await writer.CreateFoldersAsync(Path.Combine(folder, "firma.com"), _ => { }, Token);
        Assert.Equal([Path.Combine(folder, "firma.com")], Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task TheWriterOfTheServer_RefusesThem()
    {
        var source = _fx.OnPc(Photo, "A1");
        var writer = new ServerFolderWriter(Assert.Single(_fx.Folders), _fx.Log, Settings);
        foreach (var name in new[] { Script, Hidden })
        {
            var error = await Assert.ThrowsAsync<NotTransferredException>(() => writer.WriteTempAsync(source, _fx.ServerFile(name), FolderFixture.Earlier, Token));
            Assert.Equal(TransferRules.ReasonOf(name), error.Message);
        }

        var temporary = await writer.WriteTempAsync(source, _fx.ServerFile(Photo), FolderFixture.Earlier, Token);
        await Assert.ThrowsAsync<NotTransferredException>(() => writer.CommitAsync(temporary, _fx.ServerFile(Script), overwrite: false, Token));
        Assert.True(writer.TryDelete(temporary));

        await Assert.ThrowsAsync<NotTransferredException>(() => writer.CreateSubfolderAsync(_fx.ServerFile("Sklep\u2067"), Token));
        Assert.True(await writer.CreateSubfolderAsync(_fx.ServerFile("firma.com"), Token));
        Assert.Equal([_fx.ServerFile("firma.com")], Directory.GetFileSystemEntries(_fx.ServerFolder, "*", SearchOption.AllDirectories));
    }

    /// <summary>An operation that got such a file in spite of the preparation: skipped with the reason, and no folder is created for it.</summary>
    [Fact]
    public async Task TheOperations_SkipAFileTheWriterRefuses()
    {
        var program = $@"Nástroje\{Tool}";
        _fx.OnServer(program, "text");
        var item = Assert.Single(_fx.Folders);
        var check = await _fx.CheckAsync();
        var file = check.Files.Single();
        var download = new FolderDownloadItem { Item = item, Check = check, Files = [new FolderDownloadFile { File = file, Action = FolderDownloadAction.New }] };

        var summary = await _fx.ExecuteDownloadAsync(_fx.OperationService(), [download], _ => true);

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal([TextFormat.Format(Strings.Log_FolderNotDownloaded, "Programy", program, TransferRules.ReasonOf(program))], _fx.Messages);
        Assert.False(Directory.Exists(_fx.PcFolder));

        _fx.Entries.Clear();
        File.Delete(_fx.ServerFile(program));
        Directory.Delete(_fx.ServerFile("Nástroje"));
        _fx.OnPc(program, "text");
        var upload = new FolderUploadItem { Item = item, Check = check, Files = [new FolderUploadFile { File = file, Action = FolderUploadAction.New, Target = _fx.ServerFile(program), NewFolders = ["Nástroje"] }] };

        summary = await _fx.ExecuteUploadAsync(_fx.OperationService(), [upload], DateTime.UtcNow, _ => true);

        Assert.Equal((0, 1, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal([TextFormat.Format(Strings.Log_FolderNotUploaded, "Programy", program, TransferRules.ReasonOf(program))], _fx.Messages);
        Assert.Empty(Directory.GetFileSystemEntries(_fx.ServerFolder));
    }

    /// <summary>The managed files are picked by the user in Settings, one by one: whatever they are, they are transferred.</summary>
    [Fact]
    public async Task ManagedFiles_AreNotConcerned()
    {
        using var files = new OperationFixture("tisk štítků.cmd");
        Assert.Equal(1, (await files.DownloadAsync()).Done);
        Assert.True(File.Exists(files.WorkingFile("tisk štítků.cmd")));

        using var nas = new NasFixture("tisk štítků.cmd");
        nas.OnPc(@"Working\tisk štítků.cmd", "text");
        await nas.SyncAsync();
        Assert.True(File.Exists(nas.Nas("Working", "tisk štítků.cmd")));
    }

    // ------------------------------------------------------------------ The synchronization to the NAS

    [Fact]
    public async Task NasSync_LeavesThemOut_SaysItOnce_AndCountsNothingAsNotCopied()
    {
        using var nas = new NasFixture();
        var pictures = nas.AddFolder();
        nas.OnPc(@"Originals\Román A1.jpg", "A1");
        nas.OnPc($@"Originals\{Tool}", "text");
        nas.OnPc($@"Originals\{Hidden}", "text");
        nas.SyncedInFolder(pictures, "starý.bat", "původní");
        nas.OnPc(@"Originals\starý.bat", "upravený na PC", NasFixture.Later);
        var line = "Warning: " + TextFormat.Format(Strings.Log_FolderNotTransferred, "Originals", 3, $"{Tool}, starý.bat, Výkres[U+202E]fdp.txt");

        await nas.SyncAsync(NasSyncTrigger.Automatic);

        Assert.Equal([("Originals\\Román A1.jpg", "A1"), ("Originals\\starý.bat", "původní")], nas.FilesOnNas().Select(pair => (pair.Key, pair.Value)));
        Assert.Contains(line, nas.TakeLog());
        Assert.Equal(0, nas.State.Nas.NotCopied);

        await nas.SyncAsync(NasSyncTrigger.Automatic);
        await nas.SyncAsync(NasSyncTrigger.AfterOperation);
        Assert.Empty(nas.TakeLog());

        await nas.SyncAsync();
        Assert.Equal([line, "Success: " + TextFormat.Format(Strings.Log_NasSyncDone, new OperationSummary().Text)], nas.TakeLog());
        Assert.Equal(0, nas.State.Nas.NotCopied);
    }
}
