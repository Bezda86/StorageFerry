// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The writes of M3 (docs/rozbor_m3.md, 5–7 and 10.1): temporary files, writing with the check of the SHA-256, the writers
/// of the working folders and of the server, the fresh reads right before a write and the check of the working folders.
/// All in a TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class WritingTests : IDisposable
{
    private readonly OperationFixture _fx = new("Seznam.ods");

    public void Dispose() => _fx.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private WriteSettings Settings(TimeSpan? renamePause = null) =>
        new(TimeSpan.FromSeconds(5), 3, renamePause ?? TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(5), new FileSystemFreshReader(), null, _fx.Log);

    private CheckItem Item => _fx.Items.Single();

    // ------------------------------------------------------------------ Temporary files

    [Fact]
    public void TempName_StartsWithTheTarget_AndIsRecognized()
    {
        var name = TempFiles.NameFor("Stav sklepu nářadí.ods");

        Assert.Matches(@"^Stav sklepu nářadí\.ods\.sf-[0-9a-f]{8}\.tmp$", name);
        Assert.True(TempFiles.IsTempFileName(name));
        Assert.NotEqual(name, TempFiles.NameFor("Stav sklepu nářadí.ods"));
    }

    [Theory]
    [InlineData("Seznam.ods")]
    [InlineData("Seznam.ods.tmp")]
    [InlineData("Seznam.ods.sf-1234.tmp")]
    [InlineData("Seznam.ods.sf-1234567g.tmp")]
    [InlineData("~$Seznam.ods")]
    [InlineData(".sf-12345678.tmp")]
    public void OtherNames_AreNotTemporaryFiles(string name) => Assert.False(TempFiles.IsTempFileName(name));

    [Fact]
    public void ListingOfUnmanaged_LeavesTemporaryFilesOut()
    {
        var listing = new FolderListing(_fx.Ws.Pc, [new FolderEntry(TempFiles.NameFor("Seznam.ods"), 1, DateTime.UtcNow, FileAttributes.Normal), new FolderEntry("Jiný.ods", 1, DateTime.UtcNow, FileAttributes.Normal)]);

        Assert.Equal(new[] { "Jiný.ods" }, listing.Unmanaged(["Seznam.ods"]));
    }

    [Fact]
    public void ListingOfLeftovers_HasOnlyOldTemporaryFiles()
    {
        var now = DateTime.UtcNow;
        var old = TempFiles.NameFor("Seznam.ods");
        var fresh = TempFiles.NameFor("Seznam.ods");
        var listing = new FolderListing(_fx.Ws.Pc,
        [
            new FolderEntry(old, 1, now.AddMinutes(-11), FileAttributes.Normal),
            new FolderEntry(fresh, 1, now.AddMinutes(-2), FileAttributes.Normal),
            new FolderEntry("Seznam.ods", 1, now.AddDays(-3), FileAttributes.Normal),
        ]);

        Assert.Equal(new[] { old }, listing.LeftoverTemps(now));
    }

    // ------------------------------------------------------------------ Writing a temporary file

    [Fact]
    public async Task WriteNew_WritesContentHashAndTime()
    {
        var path = Path.Combine(_fx.Ws.Pc, TempFiles.NameFor("a.txt"));
        var time = new DateTime(2026, 11, 30, 13, 20, 41, DateTimeKind.Utc);
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("obsah souboru"));

        var written = await FileWriting.WriteNewAsync(source, path, time, mark: null, TimeSpan.FromSeconds(5), log: null, Token);

        Assert.Equal("obsah souboru", File.ReadAllText(path));
        Assert.Equal(FileOps.ComputeHash(path), written.Hash);
        Assert.Equal(new FileInfo(path).Length, written.Length);
        Assert.Equal(time, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public async Task WriteNew_NeverOverwritesAFile()
    {
        var path = Path.Combine(_fx.Ws.Pc, TempFiles.NameFor("a.txt"));
        TempWorkspace.WriteFile(path, "cizí soubor");
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("nové"));

        await Assert.ThrowsAsync<IOException>(() => FileWriting.WriteNewAsync(source, path, null, mark: null, TimeSpan.FromSeconds(5), log: null, Token));

        Assert.Equal("cizí soubor", File.ReadAllText(path));
    }

    [Fact]
    public async Task WriteNew_SourceFails_DeletesWhatItCreated()
    {
        var path = Path.Combine(_fx.Ws.Pc, TempFiles.NameFor("a.txt"));

        await Assert.ThrowsAsync<IOException>(() => FileWriting.WriteNewAsync(new FailingStream(), path, null, mark: null, TimeSpan.FromSeconds(5), log: null, Token));

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task WriteNew_SourceWithoutProgress_StopsAfterTheLimit()
    {
        var path = Path.Combine(_fx.Ws.Pc, TempFiles.NameFor("a.txt"));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var error = await Assert.ThrowsAsync<NoProgressException>(() => FileWriting.WriteNewAsync(new HangingStream(), path, null, mark: null, TimeSpan.FromMilliseconds(300), log: null, Token));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromMilliseconds(300), error.Limit);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Verify_DifferentContent_IsAMismatch()
    {
        var path = Path.Combine(_fx.Ws.Pc, TempFiles.NameFor("a.txt"));
        TempWorkspace.WriteFile(path, "obsah");

        await FileWriting.VerifyAsync(path, FileOps.ComputeHash(path), TimeSpan.FromSeconds(5), Token);
        await Assert.ThrowsAsync<HashMismatchException>(() => FileWriting.VerifyAsync(path, new string('0', 64), TimeSpan.FromSeconds(5), Token));
    }

    [Fact]
    public void DeleteAndRename_RefuseFilesOfTheUser()
    {
        var file = Path.Combine(_fx.Ws.Pc, "Seznam.ods");
        TempWorkspace.WriteFile(file, "soubor uživatele");

        Assert.Throws<InvalidOperationException>(() => FileWriting.TryDeleteOwn(file));
        Assert.Throws<InvalidOperationException>(() => FileWriting.Rename(file, file + ".jinak", overwrite: false));
        Assert.Equal("soubor uživatele", File.ReadAllText(file));
    }

    [Fact]
    public void Rename_OntoATargetHeldOpen_FailsAndKeepsTheTarget()
    {
        var target = Path.Combine(_fx.Ws.Pc, "Seznam.ods");
        var temporary = Path.Combine(_fx.Ws.Pc, TempFiles.NameFor("Seznam.ods"));
        TempWorkspace.WriteFile(target, "stará verze");
        TempWorkspace.WriteFile(temporary, "nová verze");

        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            var error = Assert.ThrowsAny<Exception>(() => FileWriting.Rename(temporary, target, overwrite: true));
            Assert.True(WorkingWriter.IsInUse(error));
        }

        Assert.Equal("stará verze", File.ReadAllText(target));
        Assert.True(File.Exists(temporary));
    }

    [Fact]
    public void CreateSingleFolder_CreatesOneLevelOnly()
    {
        var parent = Path.Combine(_fx.Ws.Server, "chybí");
        var child = Path.Combine(parent, "Backup");

        Assert.ThrowsAny<IOException>(() => FileWriting.CreateSingleFolder(child));
        Assert.False(Directory.Exists(parent));

        Directory.CreateDirectory(parent);
        Assert.True(FileWriting.CreateSingleFolder(child));
        Assert.False(FileWriting.CreateSingleFolder(child));
        Assert.True(Directory.Exists(child));
    }

    // ------------------------------------------------------------------ Writer of the working folders

    [Fact]
    public async Task Backup_CreatesTheFoldersAndKeepsTheTime()
    {
        var source = Path.Combine(_fx.Ws.Root, "zdroj.ods");
        var time = new DateTime(2026, 11, 25, 15, 50, 0, DateTimeKind.Utc);
        TempWorkspace.WriteFile(source, "verze", time);
        var writer = new WorkingWriter(Item, _fx.Log, Settings());

        var backup = await writer.BackupAsync(source, BackupName.For("Seznam.ods", time), time, Token);

        Assert.False(backup.AlreadyThere);
        Assert.Equal(Path.Combine(_fx.BackupFolder, BackupName.For("Seznam.ods", time)), backup.Path);
        Assert.Equal("verze", File.ReadAllText(backup.Path));
        Assert.Equal(time, File.GetLastWriteTimeUtc(backup.Path));
        Assert.Contains(TextFormat.Format(Strings.Log_FolderCreated, _fx.Group.PcRoot), _fx.Messages);
        Assert.Contains(TextFormat.Format(Strings.Log_FolderCreated, _fx.BackupFolder), _fx.Messages);
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Backup_SameContentNotTwice_OtherContentGetsNumber()
    {
        var time = new DateTime(2026, 11, 25, 15, 50, 0, DateTimeKind.Utc);
        var name = BackupName.For("Seznam.ods", time);
        var source = Path.Combine(_fx.Ws.Root, "zdroj.ods");
        var writer = new WorkingWriter(Item, _fx.Log, Settings());

        TempWorkspace.WriteFile(source, "verze 1", time);
        var first = await writer.BackupAsync(source, name, time, Token);
        var again = await writer.BackupAsync(source, name, time, Token);
        TempWorkspace.WriteFile(source, "verze 2", time);
        var other = await writer.BackupAsync(source, name, time, Token);

        Assert.True(again.AlreadyThere);
        Assert.Equal(first.Path, again.Path);
        Assert.Equal(Path.Combine(_fx.BackupFolder, BackupName.WithNumber(name, 2)), other.Path);
        Assert.Equal(2, OperationFixture.FilesIn(_fx.BackupFolder).Count);
    }

    [Fact]
    public async Task Backup_MovesOlderYearsToTheArchiveFirst_AndReportsLeftovers()
    {
        var lastYear = DateTime.UtcNow.Year - 1;
        var old = Path.Combine(_fx.BackupFolder, $"Seznam {lastYear}-12-15-10-20.ods");
        TempWorkspace.WriteFile(old, "loňská záloha", new DateTime(lastYear, 12, 15, 9, 20, 0, DateTimeKind.Utc));
        var leftover = Path.Combine(_fx.BackupFolder, TempFiles.NameFor("Seznam 2026-11-30-10-00.ods"));
        TempWorkspace.WriteFile(leftover, "přerušeno", DateTime.UtcNow.AddHours(-1));
        var source = Path.Combine(_fx.Ws.Root, "zdroj.ods");
        var now = DateTime.UtcNow;
        TempWorkspace.WriteFile(source, "letošní", now);

        await new WorkingWriter(Item, _fx.Log, Settings()).BackupAsync(source, BackupName.For("Seznam.ods", now), now, Token);

        var moved = Path.Combine(_fx.ArchiveFolder, lastYear.ToString(System.Globalization.CultureInfo.InvariantCulture), Path.GetFileName(old));
        Assert.True(File.Exists(moved));
        Assert.Contains(TextFormat.Format(Strings.Log_MovedToArchive, old, moved), _fx.Messages);
        Assert.True(File.Exists(leftover));
        Assert.Contains(_fx.Messages, message => message.Contains(Path.GetFileName(leftover), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Replace_WritesContentAndTime_OverTheTarget()
    {
        var source = Path.Combine(_fx.Ws.Root, "zdroj.ods");
        var time = new DateTime(2026, 11, 30, 8, 5, 0, DateTimeKind.Utc);
        TempWorkspace.WriteFile(source, "verze ze serveru");
        TempWorkspace.WriteFile(_fx.WorkingFile("Seznam.ods"), "stará kopie");

        await new WorkingWriter(Item, _fx.Log, Settings()).ReplaceAsync(source, _fx.WorkingFile("Seznam.ods"), time, FileOps.ComputeHash(source), Token);

        Assert.Equal("verze ze serveru", File.ReadAllText(_fx.WorkingFile("Seznam.ods")));
        Assert.Equal(time, File.GetLastWriteTimeUtc(_fx.WorkingFile("Seznam.ods")));
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Replace_TargetHeldOpen_TriesThreeTimes_KeepsTheTarget_DeletesTheTemporaryFile()
    {
        var source = Path.Combine(_fx.Ws.Root, "zdroj.ods");
        TempWorkspace.WriteFile(source, "verze ze serveru");
        TempWorkspace.WriteFile(_fx.WorkingFile("Seznam.ods"), "otevřená kopie");
        var writer = new WorkingWriter(Item, _fx.Log, Settings(renamePause: TimeSpan.FromMilliseconds(250)));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        using (new FileStream(_fx.WorkingFile("Seznam.ods"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => writer.ReplaceAsync(source, _fx.WorkingFile("Seznam.ods"), DateTime.UtcNow, FileOps.ComputeHash(source), Token));
            Assert.True(WorkingWriter.IsInUse(error));
        }

        // Three attempts: two pauses of 250 ms between them.
        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(480), $"{watch.Elapsed}");
        Assert.Equal("otevřená kopie", File.ReadAllText(_fx.WorkingFile("Seznam.ods")));
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task Replace_SourceChangedSinceItsHash_IsAMismatch()
    {
        var source = Path.Combine(_fx.Ws.Root, "zdroj.ods");
        TempWorkspace.WriteFile(source, "verze ze serveru");
        TempWorkspace.WriteFile(_fx.WorkingFile("Seznam.ods"), "stará kopie");

        await Assert.ThrowsAsync<HashMismatchException>(() =>
            new WorkingWriter(Item, _fx.Log, Settings()).ReplaceAsync(source, _fx.WorkingFile("Seznam.ods"), DateTime.UtcNow, new string('A', 64), Token));

        Assert.Equal("stará kopie", File.ReadAllText(_fx.WorkingFile("Seznam.ods")));
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task WorkingWriter_RefusesEveryPathOutsideTheRootFolder()
    {
        var source = Path.Combine(_fx.Ws.Root, "zdroj.ods");
        TempWorkspace.WriteFile(source, "obsah");
        var writer = new WorkingWriter(Item, _fx.Log, Settings());

        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.ReplaceAsync(source, _fx.ServerFile("Seznam.ods"), DateTime.UtcNow, FileOps.ComputeHash(source), Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.EnsureFolderAsync(Path.Combine(_fx.Ws.Server, "Nová"), Token));

        Assert.False(Directory.Exists(Path.Combine(_fx.Ws.Server, "Nová")));
        Assert.Equal("obsah Seznam.ods", File.ReadAllText(_fx.ServerFile("Seznam.ods")));
    }

    /// <summary>
    /// The files of a managed folder are written only under it (docs/bezpecnost.md, finding 6): not into Working next to it
    /// and not next to the folder itself. The folder and the missing root folder above it are created.
    /// </summary>
    [Theory]
    [InlineData(@"..\Working\Podvržený.ods")]
    [InlineData(@"Sklep\..\..\Podvržený.ods")]
    public async Task WorkingWriter_OfAManagedFolder_WritesOnlyUnderThatFolder(string forged)
    {
        _fx.Group.ManagedFolders.Add(new ManagedFolder { Name = "Originals" });
        var item = Assert.Single(FolderCheckItem.ManagedFolders(_fx.Settings));
        var source = Path.Combine(_fx.Ws.Root, "zdroj.ods");
        TempWorkspace.WriteFile(source, "obsah");
        var writer = new WorkingWriter(item, _fx.Log, Settings());
        var target = Path.Combine(item.PcFolder!, "Román A1.jpg");
        await writer.EnsureFolderAsync(item.PcFolder!, Token);
        var temporary = await writer.WriteTempAsync(source, target, DateTime.UtcNow, Token);
        var working = Directory.CreateDirectory(Path.Combine(_fx.Group.PcRoot, "Working")).FullName;
        var outside = Path.Combine(item.PcFolder!, forged);

        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CreateFoldersAsync(Path.Combine(outside, "..", "Nová"), _ => { }, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.WriteTempAsync(source, outside, DateTime.UtcNow, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CommitAsync(temporary, outside, overwrite: true, Token));
        // In place of the folder: its temporary file would lie next to it.
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.WriteTempAsync(source, item.PcFolder!, DateTime.UtcNow, Token));
        await writer.CommitAsync(temporary, target, overwrite: false, Token);

        Assert.Equal([target], Directory.GetFiles(_fx.Group.PcRoot, "*", SearchOption.AllDirectories));
        Assert.Equal([item.PcFolder!, working], Directory.GetDirectories(_fx.Group.PcRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
    }

    // ------------------------------------------------------------------ Writer of the server

    [Fact]
    public async Task ServerWriter_CreatesOnlyTheBackupFolder_NeverTheMainFolder()
    {
        var writer = new ServerWriter(Item, _fx.Log, Settings());

        Assert.True(await writer.EnsureBackupFolderAsync(Token));
        Assert.False(await writer.EnsureBackupFolderAsync(Token));
        Assert.True(Directory.Exists(_fx.ServerBackupFolder));

        Directory.Delete(_fx.ServerBackupFolder);
        foreach (var file in Directory.GetFiles(_fx.Group.ServerRoot))
            File.Delete(file);
        Directory.Delete(_fx.Group.ServerRoot);

        await Assert.ThrowsAnyAsync<IOException>(() => writer.EnsureBackupFolderAsync(Token));
        Assert.False(Directory.Exists(_fx.Group.ServerRoot));
    }

    [Fact]
    public async Task ServerWriter_BackupNeverOverwrites_AndStaysInTheBackupFolder()
    {
        var writer = new ServerWriter(Item, _fx.Log, Settings());
        await writer.EnsureBackupFolderAsync(Token);
        var taken = Path.Combine(_fx.ServerBackupFolder, "Seznam 2026-11-30-10-00.ods");
        TempWorkspace.WriteFile(taken, "dřívější záloha");

        var copy = await writer.CopyCurrentToTempAsync(File.GetLastWriteTimeUtc(_fx.ServerFile("Seznam.ods")), Token);

        await Assert.ThrowsAnyAsync<IOException>(() => writer.MoveIntoBackupAsync(copy, taken, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.MoveIntoBackupAsync(copy, Path.Combine(_fx.Group.ServerRoot, "jinam.ods"), Token));
        Assert.Equal("dřívější záloha", File.ReadAllText(taken));
        Assert.True(writer.TryDelete(copy));
        Assert.Empty(_fx.TempFilesLeft());
    }

    // ------------------------------------------------------------------ Local temporary folder

    [Fact]
    public void LocalTemp_Prepare_DeletesOnlyTemporaryFilesOfTheApplication()
    {
        var leftover = Path.Combine(_fx.LocalTempFolder, TempFiles.NameFor("Seznam.ods"));
        var other = Path.Combine(_fx.LocalTempFolder, "jiný.txt");
        TempWorkspace.WriteFile(leftover, "po pádu");
        TempWorkspace.WriteFile(other, "cizí");

        new LocalTemp(_fx.LocalTempFolder).Prepare();

        Assert.False(File.Exists(leftover));
        Assert.True(File.Exists(other));
    }

    // ------------------------------------------------------------------ Fresh reads

    [Fact]
    public void FreshFacts_ComeFromTheOpenFile()
    {
        var path = _fx.ServerFile("Seznam.ods");
        var time = new DateTime(2026, 11, 30, 13, 20, 41, 123, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, time);
        var reader = new FileSystemFreshReader();

        var facts = reader.ReadFacts(path);

        Assert.Equal(new FileFacts(true, new FileInfo(path).Length, time), facts);
        Assert.False(reader.ReadFacts(path + ".chybí").Exists);
        Assert.False(reader.ReadFacts(Path.Combine(_fx.Ws.Server, "chybí", "a.ods")).Exists);
    }

    [Fact]
    public void FreshFacts_DoNotBlockAColleague()
    {
        var path = _fx.ServerFile("Seznam.ods");
        using var colleague = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Write);

        Assert.True(new FileSystemFreshReader().ReadFacts(path).Exists);
        colleague.WriteByte(65);
    }

    [Fact]
    public void FreshLock_FindsLibreOfficeAndOffice_ByName_WithSizeAndTime()
    {
        var reader = new FileSystemFreshReader();
        var file = _fx.ServerFile("Seznam.ods");
        Assert.Null(reader.FindLock(file));

        var lockPath = TempWorkspace.CreateLibreOfficeLock(file, "Kája Novák", "PC-SKLEP");
        var time = new DateTime(2026, 12, 8, 6, 45, 12, 345, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(lockPath, time);
        Assert.Equal(new FoundLock(LockApplication.LibreOffice, lockPath, new FileFacts(true, new FileInfo(lockPath).Length, time)), reader.FindLock(file));

        File.Delete(lockPath);
        var owner = TempWorkspace.CreateOfficeOwnerFile(file, "Jana Dvořáková", ownerName: "~$znam.ods");
        var office = reader.FindLock(file);
        Assert.Equal(LockApplication.MicrosoftOffice, office?.Application);
        Assert.Equal(owner, office?.LockFilePath);
        Assert.Equal(new FileInfo(owner).Length, office?.Facts?.Length);
    }

    [Fact]
    public void FreshLock_HeldAloneByAnotherProgram_IsFound_ItsContentIsNotRead()
    {
        var file = _fx.ServerFile("Seznam.ods");
        var lockPath = TempWorkspace.CreateLibreOfficeLock(file, "Kája Novák", "PC-SKLEP");

        // Nobody can read the content now; the lock is found through its attributes (docs/rozbor_m3.md, 22.4).
        using (new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var found = new FileSystemFreshReader().FindLock(file);
            Assert.Equal(new FileInfo(lockPath).Length, found?.Facts?.Length);
        }
    }

    [Fact]
    public void FreshLock_ThatCannotBeOpened_StillCounts()
    {
        var file = _fx.ServerFile("Seznam.ods");
        var lockPath = Path.Combine(Path.GetDirectoryName(file)!, LockDetector.LibreOfficeLockName("Seznam.ods"));
        Directory.CreateDirectory(lockPath);

        var found = new FileSystemFreshReader().FindLock(file);

        Assert.Equal(new FoundLock(LockApplication.LibreOffice, lockPath, null), found);
    }

    // ------------------------------------------------------------------ Check of the working folders before the first write

    [Fact]
    public void Guard_LocalWorkingFolders_Pass()
    {
        Assert.Empty(WorkingFoldersGuard.Check(_fx.Settings, _fx.Items, _fx.Drives));
    }

    [Fact]
    public void Guard_OutsideTheTemporaryMode_RefusesANetworkDrive()
    {
        _fx.Group.PcRoot = @"P:\Úkoly\UKÁZKA 1";
        _fx.Drives.Network("P", @"\\NAS\Data");

        var error = Assert.Single(WorkingFoldersGuard.Check(_fx.Settings, _fx.Items, _fx.Drives));

        Assert.Equal(TextFormat.Format(Strings.Settings_Error_PcRootOnNetwork, "UKÁZKA 1", @"P:\Úkoly\UKÁZKA 1"), error);
    }

    [Fact]
    public void Guard_InTheTemporaryMode_RefusesTheServerOfAMainFolder()
    {
        _fx.Settings.WorkingFoldersOnNas = true;
        _fx.Group.ServerRoot = @"\\server\firma\UKÁZKA 1";
        _fx.Group.PcRoot = @"U:\UKÁZKA 1";

        _fx.Drives.Network("U", @"\\NAS\Kopie");
        Assert.Empty(WorkingFoldersGuard.Check(_fx.Settings, _fx.Items, _fx.Drives));

        // U: has been mapped to the company server since the settings were saved.
        _fx.Drives.Network("U", @"\\server\firma");
        Assert.Contains(WorkingFoldersGuard.Check(_fx.Settings, _fx.Items, _fx.Drives),
            error => error == TextFormat.Format(Strings.Settings_Error_WorkingRootOnServer, "UKÁZKA 1", @"U:\UKÁZKA 1", "server", "UKÁZKA 1"));

        _fx.Drives.Network("U", null);
        Assert.Contains(WorkingFoldersGuard.Check(_fx.Settings, _fx.Items, _fx.Drives),
            error => error == TextFormat.Format(Strings.Settings_Error_ServerOfPathUnknown, "UKÁZKA 1", @"U:\UKÁZKA 1"));
    }

    // ------------------------------------------------------------------ Streams of the tests

    private sealed class FailingStream : Stream
    {
        private int _reads;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) =>
            _reads++ == 0 ? Fill(buffer, offset, count) : throw new IOException("The network name is no longer available.");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_reads++ > 0)
                throw new IOException("The network name is no longer available.");
            buffer.Span[..10].Fill(65);
            return ValueTask.FromResult(10);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private static int Fill(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)65, offset, Math.Min(count, 10));
            return Math.Min(count, 10);
        }
    }

    private sealed class HangingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
