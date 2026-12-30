// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// A folder group with one managed folder for the tests of the managed folders, all in a <see cref="TempWorkspace"/>
/// (CLAUDE.md, rule 8): the managed folder on the "server" (created), its copy on the "PC" (not created) and the state
/// with the baselines recorded the way the download of M3b records them (docs/rozbor_m3b.md, 4.1).
/// </summary>
internal sealed class FolderFixture : IDisposable
{
    /// <summary>A time well in the past for the files written by the tests (the check compares times within 2 s).</summary>
    public static readonly DateTime Earlier = DateTime.UtcNow.AddHours(-3);

    public FolderFixture(string folderName = "Originals", bool withNas = false)
    {
        Group = Ws.CreateGroup("UKÁZKA 1", withNas);
        Folder = new ManagedFolder { Name = folderName };
        Group.ManagedFolders.Add(Folder);
        Settings = TempWorkspace.CreateSettings(Group);
        Directory.CreateDirectory(ServerFolder);
        Log.EntryAdded += (_, entry) => Entries.Enqueue(entry);
    }

    public TempWorkspace Ws { get; } = new();

    public FolderGroup Group { get; }

    public ManagedFolder Folder { get; }

    public AppSettings Settings { get; }

    public SyncStateData State { get; } = new();

    public string ServerFolder => Path.Combine(Group.ServerRoot, Folder.Name);

    public string PcFolder => Path.Combine(Group.PcRoot, Folder.Name);

    public string ServerFile(string relativePath) => Path.Combine(ServerFolder, relativePath);

    public string PcFile(string relativePath) => Path.Combine(PcFolder, relativePath);

    public IReadOnlyList<FolderCheckItem> Folders => FolderCheckItem.ManagedFolders(Settings);

    /// <summary>The temporary mode: the working folders lie on the "NAS" (docs/slozky.md). To be called first.</summary>
    public void UseTemporaryMode()
    {
        Settings.WorkingFoldersOnNas = true;
        Group.PcRoot = Path.Combine(Ws.Nas, "UKÁZKA 1");
    }

    /// <summary>Adds another managed folder to the group (created on the server); returns it.</summary>
    public ManagedFolder AddFolder(string name, bool createOnServer = true)
    {
        var folder = new ManagedFolder { Name = name };
        Group.ManagedFolders.Add(folder);
        if (createOnServer)
            Directory.CreateDirectory(Path.Combine(Group.ServerRoot, name));
        return folder;
    }

    /// <summary>Writes a file into the managed folder on the server; by default with a time three hours ago.</summary>
    public string OnServer(string relativePath, string content, DateTime? lastWriteUtc = null)
    {
        var path = ServerFile(relativePath);
        TempWorkspace.WriteFile(path, content, lastWriteUtc ?? Earlier);
        return path;
    }

    /// <summary>Writes a file into the managed folder on the PC; by default with a time three hours ago.</summary>
    public string OnPc(string relativePath, string content, DateTime? lastWriteUtc = null)
    {
        var path = PcFile(relativePath);
        TempWorkspace.WriteFile(path, content, lastWriteUtc ?? Earlier);
        return path;
    }

    /// <summary>Like a download: the file from the server is copied to the PC with its time and its baseline is recorded.</summary>
    public void Download(string relativePath) => Baselines.DownloadFolderFile(Group, Folder, relativePath, State);

    /// <summary>Files of both sides with their baselines: "foto 01.jpg", "foto 02.jpg" … Returns their names.</summary>
    public List<string> SyncedPhotos(int count)
    {
        var names = Enumerable.Range(1, count).Select(number => $"foto {number:00}.jpg").ToList();
        foreach (var name in names)
            Synced(name, name);
        return names;
    }

    /// <summary>Files with the same content on both sides, another time and no baseline: "foto 01.jpg" … Returns their names.</summary>
    public List<string> NotCompared(int count, string? folder = null)
    {
        folder ??= Folder.Name;
        var names = Enumerable.Range(1, count).Select(number => $"foto {number:00}.jpg").ToList();
        foreach (var name in names)
        {
            TempWorkspace.WriteFile(Path.Combine(Group.ServerRoot, folder, name), folder + " " + name, Earlier);
            TempWorkspace.WriteFile(Path.Combine(Group.PcRoot, folder, name), folder + " " + name, Earlier.AddHours(1));
        }
        return names;
    }

    /// <summary>Overwrites the files on the server at once, an hour after the download.</summary>
    public void OverwrittenOnServer(IEnumerable<string> names)
    {
        foreach (var name in names)
            OnServer(name, "zašifrováno na serveru " + name, Earlier.AddHours(1));
    }

    /// <summary>Overwrites the files on the PC at once, an hour after the download.</summary>
    public void OverwrittenOnPc(IEnumerable<string> names)
    {
        foreach (var name in names)
            OnPc(name, "zašifrováno na PC " + name, Earlier.AddHours(1));
    }

    /// <summary>The same file on both sides with its baseline (written on the server, then downloaded).</summary>
    public void Synced(string relativePath, string content, DateTime? lastWriteUtc = null)
    {
        OnServer(relativePath, content, lastWriteUtc);
        Download(relativePath);
    }

    public ServerSyncService Service(
        ICheckReader? reader = null,
        Func<string, bool>? exists = null,
        TimeSpan? probeTimeout = null,
        TimeSpan? readTimeout = null) =>
        CheckFixture.CreateService(reader, exists, probeTimeout: probeTimeout, readTimeout: readTimeout);

    /// <summary>Check server with the managed folders only; the result of the (first) folder.</summary>
    public async Task<FolderCheckResult> CheckAsync(ServerSyncService? service = null) =>
        (await (service ?? Service()).CheckAsync([], Folders, State, cancellationToken: TestContext.Current.CancellationToken)).Folders[0];

    /// <summary>The check after the start (working folders only) with the managed folders only; the result of the (first) folder.</summary>
    public async Task<FolderCheckResult> CheckLocalAsync(ServerSyncService? service = null) =>
        (await (service ?? Service()).CheckLocalAsync([], Folders, State, cancellationToken: TestContext.Current.CancellationToken)).Folders[0];

    // ------------------------------------------------------------------ The download and the upload (docs/rozbor_m3b.md, 6 and 7)

    public AppLog Log { get; private set; } = new(null);

    /// <summary>log.txt in the workspace, for the lines that go only there; returns its path. To be called first.</summary>
    public string UseLogFile()
    {
        var path = Path.Combine(Ws.AppData, "log.txt");
        Log = new AppLog(path);
        Log.EntryAdded += (_, entry) => Entries.Enqueue(entry);
        return path;
    }

    /// <summary>The lines of the window of the log (not the lines only for log.txt).</summary>
    public ConcurrentQueue<LogEntry> Entries { get; } = new();

    public IEnumerable<string> Messages => Entries.Select(entry => entry.Message);

    public FakeDriveLookup Drives { get; } = new();

    /// <summary>How many times the operation saved state.json.</summary>
    public int Saves { get; private set; }

    /// <summary>Points the operation went through, in order.</summary>
    public ConcurrentQueue<(OperationPoint Point, string Path)> Points { get; } = new();

    /// <summary>What happens at a point – an error or a colleague; nothing by default.</summary>
    public Action<OperationPoint, string>? OnPoint { get; set; }

    public void SaveState() => Saves++;

    /// <summary>
    /// The service of the operations with short limits, no gap before the final check and the hook at every point; with a
    /// <see cref="LostConnection"/> the roots and folders are asked through it too, within its limit.
    /// </summary>
    public ServerSyncService OperationService(ICheckReader? reader = null, IFreshReader? freshReader = null, TimeSpan? finalCheckGap = null, TimeProvider? clock = null, Func<string, bool>? exists = null)
    {
        var connection = freshReader as LostConnection;
        exists ??= connection is null ? null : connection.Exists;
        var limit = connection?.Limit ?? TimeSpan.FromSeconds(5);
        return new()
        {
            Reader = reader ?? new FileSystemCheckReader(),
            FreshReader = freshReader ?? new FileSystemFreshReader(),
            Processes = new FakeProcessList(),
            NewRound = exists is null ? timeout => new ReachabilityCache(timeout) : timeout => new ReachabilityCache(timeout, exists),
            ProbeTimeout = limit,
            ReadTimeout = limit,
            NoProgressTimeout = limit,
            FinalCheckGap = finalCheckGap ?? TimeSpan.Zero,
            RenameAttempts = 3,
            RenamePause = TimeSpan.FromMilliseconds(50),
            LocalTempFolder = Path.Combine(Ws.Root, "localtemp"),
            Clock = clock ?? TimeProvider.System,
            Checkpoint = (point, path) =>
            {
                Points.Enqueue((point, path));
                connection?.At(point, path);
                OnPoint?.Invoke(point, path);
            },
        };
    }

    /// <summary>The preparation of the download with the managed folders only; the plan of the (first) folder.</summary>
    public async Task<FolderDownloadItem> PlanDownloadAsync(ServerSyncService? service = null) =>
        (await (service ?? OperationService()).PlanDownloadAsync([], Folders, State, cancellationToken: TestContext.Current.CancellationToken)).Folders[0];

    /// <summary>
    /// The window of the download: the preparation, in each folder the files <paramref name="choose"/> checks (default: the
    /// default choice – new and changed) with the baselines, the download. <paramref name="confirmed"/> = Yes to the question
    /// about a mass change; without it the operation gets what the window would never let through.
    /// </summary>
    public async Task<OperationSummary> DownloadAsync(ServerSyncService? service = null, Func<FolderDownloadFile, bool>? choose = null, bool confirmed = false)
    {
        service ??= OperationService();
        var plan = await service.PlanDownloadAsync([], Folders, State, cancellationToken: TestContext.Current.CancellationToken);
        return await ExecuteDownloadAsync(service, plan.Folders, choose, confirmed);
    }

    /// <summary>The download of the given plan with the files <paramref name="choose"/> checks and the baselines.</summary>
    public Task<OperationSummary> ExecuteDownloadAsync(ServerSyncService service, IEnumerable<FolderDownloadItem> plan, Func<FolderDownloadFile, bool>? choose = null, bool confirmed = false, IProgress<OperationProgress>? progress = null)
    {
        choose ??= file => file.SelectedByDefault;
        var choices = plan
            .Where(folder => folder.CanDownload)
            .Select(folder => new FolderDownloadChoice(folder, folder.Files.Where(file => file.Action == FolderDownloadAction.Baseline || (file.Action != FolderDownloadAction.Blocked && choose(file))).ToList(), confirmed))
            .ToList();
        return service.ExecuteDownloadAsync([], choices, State, Settings, Drives, Log, SaveState, progress, TestContext.Current.CancellationToken);
    }

    /// <summary>The preparation of the upload with the managed folders only.</summary>
    public Task<UploadPlan> PrepareUploadAsync(ServerSyncService? service = null) =>
        (service ?? OperationService()).PrepareUploadAsync([], Folders, State, cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>The preparation of the upload; the plan of the (first) folder, or null when the window would not show it.</summary>
    public async Task<FolderUploadItem?> PlanUploadAsync(ServerSyncService? service = null) =>
        (await PrepareUploadAsync(service)).Folders.FirstOrDefault();

    /// <summary>
    /// The window of the upload: the preparation, in each folder the files <paramref name="choose"/> checks (default: the
    /// default choice – new and changed) with the baselines, the upload; <paramref name="confirmed"/> as in the download.
    /// </summary>
    public async Task<OperationSummary> UploadAsync(ServerSyncService? service = null, Func<FolderUploadFile, bool>? choose = null, bool confirmed = false)
    {
        service ??= OperationService();
        var plan = await PrepareUploadAsync(service);
        return await ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc, choose, confirmed: confirmed);
    }

    /// <summary>The upload of the given plan with the files <paramref name="choose"/> checks and the baselines (a folder without a checked file does not take part).</summary>
    public Task<OperationSummary> ExecuteUploadAsync(ServerSyncService service, IEnumerable<FolderUploadItem> plan, DateTime preparedAtUtc, Func<FolderUploadFile, bool>? choose = null, IProgress<OperationProgress>? progress = null, bool confirmed = false)
    {
        choose ??= file => file.SelectedByDefault;
        var choices = plan
            .Where(folder => folder.CanUpload)
            .Select(folder => (Folder: folder, Chosen: folder.Files.Where(file => file.Action is not FolderUploadAction.Baseline and not FolderUploadAction.Blocked && choose(file)).ToList()))
            .Where(pair => pair.Chosen.Count > 0)
            .Select(pair => new FolderUploadChoice(pair.Folder, pair.Folder.Files.Where(file => file.Action == FolderUploadAction.Baseline || pair.Chosen.Contains(file)).ToList(), confirmed))
            .ToList();
        return service.ExecuteUploadAsync([], choices, preparedAtUtc, State, Settings, Drives, Log, SaveState, progress, TestContext.Current.CancellationToken);
    }

    /// <summary>Temporary files of the application anywhere in the workspace.</summary>
    public List<string> TempFilesLeft() =>
        Directory.GetFiles(Ws.Root, "*", SearchOption.AllDirectories)
            .Where(path => TempFiles.IsTempFileName(Path.GetFileName(path)))
            .ToList();

    public void Dispose() => Ws.Dispose();
}
