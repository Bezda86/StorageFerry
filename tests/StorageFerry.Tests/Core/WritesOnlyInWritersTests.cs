// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.RegularExpressions;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Rules 1 and 5 of CLAUDE.md in the source code (docs/rozbor_m3.md, 12 and 17; docs/rozbor_m4.md, 15): in Core only the
/// writers write – the download, the upload and the synchronization to the NAS go through them –, the writer of the server
/// is created only by the upload, the one of the NAS only by the synchronization, and the primitives of writing are used
/// only by the writers.
/// </summary>
public sealed class WritesOnlyInWritersTests
{
    /// <summary>Calls that create, change, move or delete files or folders (the list of the test of M2).</summary>
    private static readonly string[] Writes =
    [
        "File.Copy", "File.Move", "File.Delete", "File.Replace", "File.Create", "File.Write", "File.AppendAll", "File.Set",
        "File.Encrypt", "File.Decrypt", "Directory.Create", "Directory.Delete", "Directory.Move", "Directory.Set",
        "FileMode.Create", "FileMode.OpenOrCreate", "FileMode.Append", "FileMode.Truncate", "FileAccess.Write", "FileAccess.ReadWrite",
        ".MoveTo(", ".CopyTo(", ".Delete(", "CreateSubdirectory", "SetLastWriteTime", "SetCreationTime", "SetLastAccessTime", "SetAttributes",
        "StreamWriter", "WriteAllText", "WriteAllBytes", "CreateDirectoryW",
    ];

    /// <summary>The files of Core that may write, and what they write.</summary>
    private static readonly string[] Writers =
    [
        "Services/FileWriting.cs",      // temporary files, rename, own temporary files, one folder (M3)
        "Services/WorkingWriter.cs",    // folders of the working folders (M3)
        "Services/LocalTemp.cs",        // %TEMP%\StorageFerry (M3)
        "Services/YearlyArchive.cs",    // moves from Backup to Archive (M1b)
        "Services/AppDataStore.cs",     // settings.json and state.json (M1)
        "Services/AppLog.cs",           // log.txt (M1)
        "Updates/ProgramFolder.cs",     // an empty file in the folder of the application, deleted at once (M5)
        "Updates/UpdateService.cs",     // the downloaded package of a new version in the folder of Velopack (M5)
    ];

    private static string CoreFolder => Path.Combine(Repository.Root, "src", "StorageFerry.Core");

    private static IEnumerable<(string Relative, string Source)> SourcesOfCore() =>
        Directory.GetFiles(CoreFolder, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(path => (Path.GetRelativePath(CoreFolder, path).Replace('\\', '/'), File.ReadAllText(path)));

    [Fact]
    public void OnlyTheWritersWrite()
    {
        var found = SourcesOfCore()
            .Where(file => !Writers.Contains(file.Relative))
            .SelectMany(file => Writes.Where(call => file.Source.Contains(call, StringComparison.Ordinal)).Select(call => $"{file.Relative}: {call}"))
            .ToList();

        Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
    }

    [Fact]
    public void TheWriterOfTheServer_IsCreatedOnlyByTheUpload()
    {
        var creating = SourcesOfCore().Where(file => file.Source.Contains("new ServerWriter(", StringComparison.Ordinal)).Select(file => file.Relative);

        Assert.Equal(new[] { "Services/ServerSyncService.Upload.cs" }, creating);
    }

    /// <summary>The writer of the managed folders on the server is created only by their upload (docs/rozbor_m3b.md, 7.3 and 17).</summary>
    [Fact]
    public void TheWriterOfTheManagedFoldersOnTheServer_IsCreatedOnlyByTheUpload()
    {
        var creating = SourcesOfCore().Where(file => file.Source.Contains("new ServerFolderWriter(", StringComparison.Ordinal)).Select(file => file.Relative);
        var naming = SourcesOfCore()
            .Where(file => file.Source.Contains("ServerFolderWriter", StringComparison.Ordinal))
            .Select(file => file.Relative)
            .Order(StringComparer.Ordinal);

        Assert.Equal(new[] { "Services/ServerSyncService.FolderUpload.cs" }, creating);
        Assert.Equal(new[] { "Services/ServerFolderWriter.cs", "Services/ServerSyncService.FolderUpload.cs" }, naming);
    }

    /// <summary>
    /// The upload of a managed folder runs only from ExecuteUploadAsync – after the confirmation of the window (CLAUDE.md,
    /// rule 1) – and the upload of one of its files only from the upload of the folder.
    /// </summary>
    [Fact]
    public void TheUploadOfTheManagedFolders_RunsOnlyFromExecuteUploadAsync()
    {
        var calls = SourcesOfCore()
            .SelectMany(file => Regex.Matches(file.Source, @"(?<!Task<int> )\bUploadFolderAsync\(").Select(_ => file.Relative))
            .ToList();
        Assert.Equal(new[] { "Services/ServerSyncService.Upload.cs" }, calls);

        var upload = File.ReadAllText(Path.Combine(CoreFolder, "Services", "ServerSyncService.Upload.cs"));
        var execute = upload.IndexOf("public async Task<OperationSummary> ExecuteUploadAsync(", StringComparison.Ordinal);
        var next = upload.IndexOf("private async Task<FileOutcome> UploadOneAsync(", StringComparison.Ordinal);
        var call = upload.IndexOf("UploadFolderAsync(", StringComparison.Ordinal);
        Assert.True(execute >= 0 && execute < call && call < next, "UploadFolderAsync is called outside ExecuteUploadAsync.");

        var folderUpload = File.ReadAllText(Path.Combine(CoreFolder, "Services", "ServerSyncService.FolderUpload.cs"));
        Assert.Single(Regex.Matches(folderUpload, @"await UploadFolderFileAsync\("));
        Assert.DoesNotContain(SourcesOfCore(), file => file.Relative != "Services/ServerSyncService.FolderUpload.cs" && file.Source.Contains("UploadFolderFileAsync", StringComparison.Ordinal));
    }

    [Fact]
    public void ThePrimitivesOfWriting_AreUsedOnlyByTheWriters()
    {
        var users = SourcesOfCore()
            .Where(file => file.Relative != "Services/FileWriting.cs" && file.Source.Contains("FileWriting.", StringComparison.Ordinal))
            .Select(file => file.Relative)
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            new[]
            {
                "Services/LocalTemp.cs", "Services/NasWriter.cs", "Services/RootedWriter.cs", "Services/ServerFolderWriter.cs",
                "Services/ServerWriter.cs", "Services/WorkingWriter.cs",
            },
            users);
    }

    /// <summary>The operations of M3, of the managed folders of M3b (docs/rozbor_m3b.md, 18) and the synchronization of M4.</summary>
    public static TheoryData<string> Operations => new()
    {
        "Services/ServerSyncService.Download.cs",
        "Services/ServerSyncService.Upload.cs",
        "Services/ServerSyncService.Operations.cs",
        "Services/ServerSyncService.FolderDownload.cs",
        "Services/ServerSyncService.FolderUpload.cs",
        "Services/ServerSyncService.FolderOutage.cs",
        "Services/FolderOutage.cs",
        "Services/FolderReport.cs",
        "Services/NasSyncService.cs",
        "Services/NasSyncService.Compare.cs",
        "Services/NasSyncService.Sync.cs",
        "Services/NasSyncService.SyncFolders.cs",
        "Services/NasReport.cs",
        "Services/NasPlan.cs",
    };

    [Theory]
    [MemberData(nameof(Operations))]
    public void TheOperations_WriteOnlyThroughTheWriters(string name)
    {
        var source = File.ReadAllText(Path.Combine(CoreFolder, name));

        Assert.DoesNotContain(Writes, call => source.Contains(call, StringComparison.Ordinal));
    }

    /// <summary>The download of the managed folders writes only through the writer of the working folders, never through one of the server.</summary>
    [Fact]
    public void TheDownloadOfTheManagedFolders_UsesOnlyTheWriterOfTheWorkingFolders()
    {
        var source = File.ReadAllText(Path.Combine(CoreFolder, "Services", "ServerSyncService.FolderDownload.cs"));

        Assert.Contains("new WorkingWriter(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ServerWriter", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ServerFolderWriter", source, StringComparison.Ordinal);
    }

    /// <summary>The upload of the managed folders writes only to the server, through its writer – nothing on the PC (no backups, 7.3).</summary>
    [Fact]
    public void TheUploadOfTheManagedFolders_UsesOnlyTheWriterOfTheServer()
    {
        var source = File.ReadAllText(Path.Combine(CoreFolder, "Services", "ServerSyncService.FolderUpload.cs"));

        Assert.Contains("new ServerFolderWriter(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("new WorkingWriter(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("new ServerWriter(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("LocalTemp", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// The writer of the managed folders on the server: each write is guarded to lie under the managed folder and not to be
    /// the folder itself, a folder is created only one level at a time (never the folders above it), and nothing is
    /// deleted but its own temporary files (CLAUDE.md, rule 2).
    /// </summary>
    [Fact]
    public void TheWriterOfTheManagedFoldersOnTheServer_WritesOnlyUnderTheFolder()
    {
        var source = File.ReadAllText(Path.Combine(CoreFolder, "Services", "ServerFolderWriter.cs"));

        Assert.Contains("normalized.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)", source, StringComparison.Ordinal);
        Assert.Contains("FileWriting.CreateSingleFolder(", source, StringComparison.Ordinal);
        Assert.Equal(
            new[] { "FileWriting.CreateSingleFolder", "FileWriting.Rename", "FileWriting.TryDeleteOwn", "FileWriting.VerifyAsync", "FileWriting.WriteNewAsync" },
            Regex.Matches(source, @"FileWriting\.\w+").Select(match => match.Value).Distinct().Order(StringComparer.Ordinal));
        foreach (var method in new[] { "public async Task<bool> CreateSubfolderAsync(", "public async Task<WrittenTemp> WriteTempAsync(", "public Task VerifyAsync(", "public async Task CommitAsync(" })
            Assert.Contains("Guard(", BodyOf(source, method), StringComparison.Ordinal);
    }

    /// <summary>
    /// Rule 10 of CLAUDE.md (docs/rozbor_m4b.md, 3.4 and 7): each write that lies in a folder under the root folder of the
    /// group – on the server under the main folder – asks right before it whether a folder on the way is a link: every
    /// new folder, every temporary file and every rename. The other writes to the server lie directly in the main folder.
    /// </summary>
    [Theory]
    [InlineData("ServerWriter.cs", "public async Task<bool> EnsureBackupFolderAsync(", "EnsureBackupIsNoLinkAsync(", "FileWriting.CreateSingleFolder(")]
    [InlineData("ServerWriter.cs", "public async Task MoveIntoBackupAsync(", "EnsureBackupIsNoLinkAsync(", "FileWriting.Rename(")]
    [InlineData("ServerFolderWriter.cs", "public async Task<bool> CreateSubfolderAsync(", "_links.EnsureNoLinkAsync(path", "FileWriting.CreateSingleFolder(")]
    [InlineData("ServerFolderWriter.cs", "public async Task<WrittenTemp> WriteTempAsync(", "_links.EnsureNoLinkAsync(Path.GetDirectoryName(target)", "FileWriting.WriteNewAsync(")]
    [InlineData("ServerFolderWriter.cs", "public async Task CommitAsync(", "_links.EnsureNoLinkAsync(Path.GetDirectoryName(target)", "FileWriting.Rename(")]
    [InlineData("RootedWriter.cs", "public async Task<WrittenTemp> WriteTempAsync(", "EnsureNoLinkAsync(FolderOf(target)", "FileWriting.WriteNewAsync(")]
    [InlineData("RootedWriter.cs", "protected async Task WriteViaTempAsync(", "EnsureNoLinkAsync(FolderOf(target)", "FileWriting.WriteNewAsync(")]
    [InlineData("RootedWriter.cs", "private async Task RenameAsync(", "EnsureNoLinkAsync(FolderOf(target)", "FileWriting.Rename(")]
    [InlineData("WorkingWriter.cs", "public override async Task CreateFoldersAsync(", "EnsureNoLinkAsync(path", "Directory.CreateDirectory(")]
    [InlineData("WorkingWriter.cs", "public async Task<BackupTargetResult> BackupAsync(", "EnsureNoLinkAsync(archiveFolder", "YearlyArchive.Prepare(")]
    [InlineData("WorkingWriter.cs", "public async Task<BackupTargetResult> BackupAsync(", "EnsureNoLinkAsync(backupFolder", "YearlyArchive.Prepare(")]
    [InlineData("NasWriter.cs", "public override async Task CreateFoldersAsync(", "ExistsAsync(path", "FileWriting.CreateSingleFolder(")]
    [InlineData("NasWriter.cs", "public async Task<BackupTargetResult> BackupAsync(", "EnsureNoLinkAsync(BackupFolder", "YearlyArchive.Prepare(")]
    [InlineData("NasWriter.cs", "public async Task<BackupTargetResult> BackupAsync(", "EnsureNoLinkAsync(_archiveFolder", "YearlyArchive.Prepare(")]
    [InlineData("YearlyArchive.cs", "public static YearlyArchiveResult Prepare(", "checkYearFolder?.Invoke(yearFolder)", "Directory.CreateDirectory(")]
    [InlineData("YearlyArchive.cs", "public static YearlyArchiveResult Prepare(", "checkYearFolder?.Invoke(yearFolder)", "Directory.Move(")]
    public void EveryWriteUnderTheRootFolder_LooksForLinksFirst(string file, string method, string look, string write)
    {
        var body = BodyOf(File.ReadAllText(Path.Combine(CoreFolder, "Services", file)), method);

        var looked = body.IndexOf(look, StringComparison.Ordinal);
        var written = body.IndexOf(write, StringComparison.Ordinal);
        Assert.True(looked >= 0 && written > looked, $"{file}, {method}: {look} is not before {write}");
    }

    /// <summary>The writes above are all there are: another place that creates a folder, a temporary file or renames needs its look for links too.</summary>
    [Theory]
    [InlineData("ServerWriter.cs", 1, 2, 2)]
    [InlineData("ServerFolderWriter.cs", 1, 1, 1)]
    [InlineData("RootedWriter.cs", 0, 2, 1)]
    [InlineData("WorkingWriter.cs", 1, 0, 0)]
    [InlineData("NasWriter.cs", 1, 0, 0)]
    public void TheWriters_HaveNoOtherWrites(string file, int folders, int temporaryFiles, int renames)
    {
        var source = File.ReadAllText(Path.Combine(CoreFolder, "Services", file));

        Assert.Equal(folders, Regex.Count(source, @"FileWriting\.CreateSingleFolder\(|Directory\.CreateDirectory\("));
        Assert.Equal(temporaryFiles, Regex.Count(source, @"FileWriting\.WriteNewAsync\("));
        Assert.Equal(renames, Regex.Count(source, @"FileWriting\.Rename\("));
        Assert.Equal(file is "WorkingWriter.cs" or "NasWriter.cs" ? 1 : 0, Regex.Count(source, @"YearlyArchive\.Prepare\("));
    }

    /// <summary>
    /// Rule 13 of CLAUDE.md (docs/rozbor_m4c.md, 4.1): every copy gets the mark "file from the internet" of its source, read
    /// before the content of the source is opened. All places that create a temporary file are here.
    /// </summary>
    [Theory]
    [InlineData("LocalTemp.cs", 1)]
    [InlineData("RootedWriter.cs", 2)]
    [InlineData("ServerWriter.cs", 2)]
    [InlineData("ServerFolderWriter.cs", 1)]
    public void EveryCopy_ReadsTheMarkOfItsSourceFirst(string file, int copies)
    {
        var source = File.ReadAllText(Path.Combine(CoreFolder, "Services", file));
        var steps = Regex.Matches(source, @"Marks\.OfAsync\((\w+),|FileOps\.OpenShared\((\w+),|FileWriting\.WriteNewAsync\(input, \w+, [^,]+(?:\(source\))?, (\w+),")
            .Select(match => match.Value.Split('(')[0] + " " + match.Groups.Cast<Group>().Skip(1).First(group => group.Success).Value)
            .Chunk(3)
            .ToList();

        Assert.Equal(copies, steps.Count);
        Assert.Equal(copies, Regex.Count(source, @"FileWriting\.WriteNewAsync\("));
        Assert.All(steps, copy =>
        {
            var from = copy[0].Split(' ')[1];
            Assert.Equal(new[] { "Marks.OfAsync " + from, "FileOps.OpenShared " + from, "FileWriting.WriteNewAsync mark" }, copy);
        });
    }

    /// <summary>
    /// The synchronization to the NAS (CLAUDE.md, rule 5; docs/rozbor_m4.md, 12.3 and 15): only it creates the writer of the
    /// NAS, and it knows no writer of the server or of the working folders – nor the service that works with the server.
    /// </summary>
    [Fact]
    public void TheWriterOfTheNas_IsCreatedOnlyByTheSynchronization()
    {
        var sources = SourcesOfCore().ToList();
        var creating = sources.Where(file => file.Source.Contains("new NasWriter(", StringComparison.Ordinal)).Select(file => file.Relative);
        Assert.Equal(new[] { "Services/NasSyncService.Sync.cs" }, creating);

        var naming = sources
            .Where(file => Regex.IsMatch(file.Source, @"(?<!cref="")\bNasWriter\b"))
            .Select(file => file.Relative)
            .Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "Services/NasSyncService.Sync.cs", "Services/NasSyncService.SyncFolders.cs", "Services/NasWriter.cs" }, naming);

        foreach (var (relative, source) in sources.Where(file => Path.GetFileName(file.Relative).StartsWith("Nas", StringComparison.Ordinal)))
        {
            foreach (var foreign in new[] { "ServerWriter", "ServerFolderWriter", "WorkingWriter", "LocalTemp", "new ServerSyncService", "ServerRoot" })
                Assert.False(source.Contains(foreign, StringComparison.Ordinal), $"{relative}: {foreign}");
        }
    }

    /// <summary>
    /// The writer of the NAS: a folder is created only one level at a time, so never the folder above the root folder of the
    /// group; every path goes through the guard of the root folder; nothing is deleted but its own temporary files; and the
    /// only move is the yearly one from Backup to Archive (CLAUDE.md, rule 5).
    /// </summary>
    [Fact]
    public void TheWriterOfTheNas_WritesOnlyUnderTheRootFolder()
    {
        var source = File.ReadAllText(Path.Combine(CoreFolder, "Services", "NasWriter.cs"));
        Assert.DoesNotContain(Writes, call => source.Contains(call, StringComparison.Ordinal));
        Assert.Equal(new[] { "FileWriting.CreateSingleFolder", "FileWriting.HashAsync" }, Primitives(source));
        Assert.Single(Regex.Matches(source, @"YearlyArchive\.Prepare\("));
        Assert.Contains("Guard(", BodyOf(source, "public override async Task CreateFoldersAsync("), StringComparison.Ordinal);

        var shared = File.ReadAllText(Path.Combine(CoreFolder, "Services", "RootedWriter.cs"));
        Assert.DoesNotContain(Writes, call => shared.Contains(call, StringComparison.Ordinal));
        Assert.Equal(new[] { "FileWriting.Rename", "FileWriting.TryDeleteOwn", "FileWriting.VerifyAsync", "FileWriting.WriteNewAsync" }, Primitives(shared));
        foreach (var method in new[] { "public async Task<WrittenTemp> WriteTempAsync(", "public Task VerifyAsync(", "public Task CommitAsync(", "protected async Task WriteViaTempAsync(" })
            Assert.Contains("Guard(", BodyOf(shared, method), StringComparison.Ordinal);

        static IEnumerable<string> Primitives(string text) =>
            Regex.Matches(text, @"FileWriting\.\w+").Select(match => match.Value).Distinct().Order(StringComparer.Ordinal);
    }

    /// <summary>The source of a method from its signature to its end.</summary>
    private static string BodyOf(string source, string method)
    {
        var start = source.IndexOf(method, StringComparison.Ordinal);
        Assert.True(start >= 0, method);
        return source[start..source.IndexOf("\n    }", start, StringComparison.Ordinal)];
    }

    [Fact]
    public void FreshReads_AreShared()
    {
        var source = File.ReadAllText(Path.Combine(CoreFolder, "Services", "FreshReader.cs"));

        Assert.Contains("FileShare.ReadWrite | FileShare.Delete", source, StringComparison.Ordinal);
        Assert.DoesNotContain(Writes, call => source.Contains(call, StringComparison.Ordinal));
    }

    /// <summary>
    /// CreateFileW can create and write files: in Core it only opens an existing file for its attributes (docs/rozbor_m3.md,
    /// 22.4) and an existing folder for reading, not where a link leads (docs/rozbor_m4b.md, 3.4), both shared.
    /// </summary>
    [Fact]
    public void CreateFileW_OnlyOpensAnExistingFileOrFolderForReading()
    {
        var users = SourcesOfCore().Where(file => file.Source.Contains("CreateFileW", StringComparison.Ordinal)).Select(file => file.Relative);
        Assert.Equal(new[] { "Services/FileOps.cs" }, users);

        var source = File.ReadAllText(Path.Combine(CoreFolder, "Services", "FileOps.cs"));
        var calls = Regex.Matches(source, @"CreateFileW\(([^;]*)\);")
            .Select(match => match.Groups[1].Value)
            .Where(arguments => !arguments.StartsWith("string ", StringComparison.Ordinal))
            .ToList();
        const string sharedAndExisting = "(uint)(FileShare.ReadWrite | FileShare.Delete), IntPtr.Zero, OpenExisting, ";
        Assert.Equal(
            new[]
            {
                "ExtendedPath(path), FileReadAttributes, " + sharedAndExisting + "0, IntPtr.Zero",
                "ExtendedPath(path), FileListDirectory | FileReadAttributes, " + sharedAndExisting + "BackupSemantics | OpenReparsePoint, IntPtr.Zero",
            },
            calls);
        foreach (var constant in new[] { "FileReadAttributes = 0x80", "FileListDirectory = 0x1", "OpenExisting = 3", "BackupSemantics = 0x02000000", "OpenReparsePoint = 0x00200000" })
            Assert.Contains($"private const uint {constant};", source, StringComparison.Ordinal);
    }
}
