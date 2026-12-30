// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// A folder group for the tests of the download and the upload, all in a <see cref="TempWorkspace"/> (CLAUDE.md, rule 8):
/// the main folder on the "server" with the files, the working folders on the "PC" (English folder names: Current,
/// Working, Backup, Archive; Backup on the server), the local temporary folder of the application in the workspace, the
/// log and the saves of the state recorded, and a hook at every point of the operations (an error, a colleague).
/// </summary>
internal sealed class OperationFixture : IDisposable
{
    public OperationFixture(params string[] fileNames)
    {
        Group = Ws.CreateGroup("UKÁZKA 1", false, fileNames);
        Settings = TempWorkspace.CreateSettings(Group);
        LocalTempFolder = Path.Combine(Ws.Root, "localtemp");
        Log.EntryAdded += (_, entry) => Entries.Enqueue(entry);
    }

    public TempWorkspace Ws { get; } = new();

    public FolderGroup Group { get; }

    public AppSettings Settings { get; }

    public SyncStateData State { get; } = new();

    public AppLog Log { get; private set; } = new(null);

    public ConcurrentQueue<LogEntry> Entries { get; } = new();

    public FakeDriveLookup Drives { get; } = new();

    public string LocalTempFolder { get; }

    /// <summary>How many times the operation saved state.json.</summary>
    public int Saves { get; private set; }

    /// <summary>Points the operation went through, in order.</summary>
    public ConcurrentQueue<(OperationPoint Point, string Path)> Points { get; } = new();

    /// <summary>What happens at a point – an error or a colleague; nothing by default.</summary>
    public Action<OperationPoint, string>? OnPoint { get; set; }

    /// <summary>log.txt in the workspace, for the lines that go only there; returns its path. To be called first.</summary>
    public string UseLogFile()
    {
        var path = Path.Combine(Ws.AppData, "log.txt");
        Log = new AppLog(path);
        Log.EntryAdded += (_, entry) => Entries.Enqueue(entry);
        return path;
    }

    public IReadOnlyList<CheckItem> Items => CheckItem.ActiveFiles(Settings);

    public TrackedFile File(string name) => Group.Files.Single(file => file.FileName == name);

    /// <summary>The temporary mode: the working folders lie on the "NAS" (docs/slozky.md). To be called first.</summary>
    public void UseTemporaryMode()
    {
        Settings.WorkingFoldersOnNas = true;
        Group.PcRoot = Path.Combine(Ws.Nas, "UKÁZKA 1");
    }

    /// <summary>Settings as from a damaged settings.json: Backup on the PC has the name of Working (docs/bezpecnost.md, finding 9).</summary>
    public void UseNameOfWorkingForBackup()
    {
        Settings.FolderNames = FolderNames.Defaults(AppLanguage.English);
        Settings.FolderNames.Backup = Settings.FolderNames.Working;
    }

    /// <summary>What the window Settings says about them.</summary>
    public static string SameNamesError => TextFormat.Format(Strings.Settings_Error_FolderNamesSame, Strings.Folder_Working, Strings.Folder_Backup);

    public string ServerFile(string name) => Path.Combine(Group.ServerRoot, name);

    public string ServerBackupFolder => Path.Combine(Group.ServerRoot, "Backup");

    public string WorkingFile(string name) => Path.Combine(Group.PcRoot, "Working", name);

    public string CurrentFile(string name) => Path.Combine(Group.PcRoot, "Current", name);

    public string BackupFolder => Path.Combine(Group.PcRoot, "Backup");

    public string ArchiveFolder => Path.Combine(Group.PcRoot, "Archive");

    public IEnumerable<string> Messages => Entries.Select(entry => entry.Message);

    /// <summary>The service with short limits, no gap before the final check and the hook at every point.</summary>
    public ServerSyncService Service(IFreshReader? freshReader = null, TimeSpan? finalCheckGap = null, TimeProvider? clock = null) => new()
    {
        Reader = new FileSystemCheckReader(),
        FreshReader = freshReader ?? new FileSystemFreshReader(),
        Processes = new FakeProcessList(),
        ProbeTimeout = TimeSpan.FromSeconds(5),
        ReadTimeout = TimeSpan.FromSeconds(5),
        NoProgressTimeout = TimeSpan.FromSeconds(5),
        FinalCheckGap = finalCheckGap ?? TimeSpan.Zero,
        RenameAttempts = 3,
        RenamePause = TimeSpan.FromMilliseconds(50),
        LocalTempFolder = LocalTempFolder,
        Clock = clock ?? TimeProvider.System,
        Checkpoint = (point, path) =>
        {
            Points.Enqueue((point, path));
            OnPoint?.Invoke(point, path);
        },
    };

    /// <summary>Like an earlier download of the application (the helper of M2): Current, Working and the baseline.</summary>
    public void Downloaded(string name) => Baselines.Download(Group, File(name), State);

    public void SaveState() => Saves++;

    /// <summary>The window of the download: the preparation, the given files checked (default: the default choice), the download.</summary>
    public async Task<OperationSummary> DownloadAsync(ServerSyncService? service = null, params string[] names)
    {
        service ??= Service();
        var plan = await service.PlanDownloadAsync(Items, State);
        var chosen = names.Length == 0
            ? plan.Items.Where(item => item.SelectedByDefault).ToList()
            : plan.Items.Where(item => names.Contains(item.Item.FileName)).ToList();
        return await service.ExecuteDownloadAsync(chosen, State, Settings, Drives, Log, SaveState);
    }

    /// <summary>The window of the upload: the preparation, the given files (default: all that can be uploaded), the upload.</summary>
    public async Task<OperationSummary> UploadAsync(ServerSyncService? service = null, params string[] names)
    {
        service ??= Service();
        var plan = await service.PrepareUploadAsync(Items, State);
        var chosen = names.Length == 0
            ? plan.Items.Where(item => item.CanUpload).ToList()
            : plan.Items.Where(item => names.Contains(item.Item.FileName)).ToList();
        return await service.ExecuteUploadAsync(chosen, plan.PreparedAtUtc, State, Settings, Drives, Log, SaveState);
    }

    /// <summary>Files directly in the folder (none when it is missing), sorted.</summary>
    public static List<string> FilesIn(string folder) =>
        Directory.Exists(folder)
            ? Directory.GetFiles(folder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToList()
            : [];

    /// <summary>Temporary files of the application anywhere in the workspace.</summary>
    public List<string> TempFilesLeft() =>
        Directory.GetFiles(Ws.Root, "*", SearchOption.AllDirectories)
            .Where(path => TempFiles.IsTempFileName(Path.GetFileName(path)))
            .ToList();

    public void Dispose() => Ws.Dispose();
}

/// <summary>The real fresh reads, only whether one folder is a link cannot be found out: access denied, or no answer.</summary>
internal sealed class UnreadableFolder(string folder, bool hangs = false) : IFreshReader, IDisposable
{
    public const string Reason = "přístup odepřen";

    private readonly FileSystemFreshReader _disk = new();
    private readonly ManualResetEventSlim _release = new();

    public FileFacts ReadFacts(string path) => _disk.ReadFacts(path);

    public FoundLock? FindLock(string filePath) => _disk.FindLock(filePath);

    public FileAttributes? ReadFolderAttributes(string path)
    {
        if (!string.Equals(path, folder, StringComparison.OrdinalIgnoreCase))
            return _disk.ReadFolderAttributes(path);
        if (!hangs)
            throw new UnauthorizedAccessException(Reason);
        _release.Wait(TimeSpan.FromSeconds(30));
        return null;
    }

    public int? ReadInternetZone(string path) => _disk.ReadInternetZone(path);

    public void Dispose()
    {
        _release.Set();
        _release.Dispose();
    }
}
