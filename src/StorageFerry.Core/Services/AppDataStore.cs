// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>What <see cref="AppDataStore.LoadAsync"/> found, each file with its error (dialog) or warning (log).</summary>
public sealed record LoadedAppData(AppSettings Settings, SyncStateData State, string? SettingsError, string? SettingsWarning, string? StateError, string? StateWarning);

/// <summary>settings.json or state.json is there and cannot be opened, not even after several seconds; the message is the one of Windows.</summary>
public sealed class AppDataUnavailableException(string path, Exception reason) : IOException(reason.Message, reason)
{
    /// <summary>Full path of the file.</summary>
    public string FilePath { get; } = path;
}

/// <summary>
/// settings.json or state.json was saved by a newer StorageFerry in a version this one does not know (docs/rozbor_m5.md,
/// 7). It would be a loss to start without it, so the application says so and ends.
/// </summary>
public sealed class NewerAppDataException(string path) : Exception("Saved by a newer version: " + path)
{
    /// <summary>Full path of the file.</summary>
    public string FilePath { get; } = path;
}

/// <summary>
/// Saves the settings (settings.json) and the state of the files (state.json) in the folder of the data of the
/// application. The caller gives the folder: the application %APPDATA%\StorageFerry or the folder of the parameter
/// --data, the tests a temporary folder – this class never chooses one by itself.
/// </summary>
public sealed class AppDataStore
{
    public const string SettingsFileName = "settings.json";
    public const string StateFileName = "state.json";
    public const string LogFileName = "log.txt";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // Letters with diacritics and characters such as & or + stay readable; the file is never part of a web page.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public AppDataStore(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        BaseDirectory = baseDirectory;
    }

    public string BaseDirectory { get; }

    public string SettingsPath => Path.Combine(BaseDirectory, SettingsFileName);

    public string StatePath => Path.Combine(BaseDirectory, StateFileName);

    public string LogPath => Path.Combine(BaseDirectory, LogFileName);

    /// <summary>How long <see cref="LoadAsync"/> tries to open a file that another program holds.</summary>
    public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The same for the language: shorter, because the window is not open yet and nothing says what is going on.</summary>
    public TimeSpan LanguageTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The pause between two attempts.</summary>
    public TimeSpan OpenPause { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Both files at the start of the application (docs/rozbor_m4c.md, 11, answer 7). Another program – a backup, an
    /// antivirus – may hold one of them for a moment: it is tried again for <see cref="OpenTimeout"/>, with its name
    /// reported to <paramref name="waiting"/>. Then the error comes out and the application must not go on: with empty data
    /// its next save would overwrite the file. Both are read before anything is converted or set aside, so nothing at all
    /// changes when one of them cannot be read or is of a newer version.
    /// </summary>
    /// <exception cref="AppDataUnavailableException">One of the files is there and cannot be opened.</exception>
    /// <exception cref="NewerAppDataException">One of the files was saved by a newer StorageFerry.</exception>
    public async Task<LoadedAppData> LoadAsync(IProgress<string>? waiting = null, CancellationToken cancellationToken = default)
    {
        var settingsJson = await ReadAsync(SettingsPath, waiting, cancellationToken).ConfigureAwait(false);
        var stateJson = await ReadAsync(StatePath, waiting, cancellationToken).ConfigureAwait(false);
        ThrowIfNewer(SettingsPath, settingsJson, AppSettings.CurrentSchemaVersion);
        ThrowIfNewer(StatePath, stateJson, SyncStateData.CurrentSchemaVersion);

        var settings = LoadSettings(settingsJson, out var settingsError, out var settingsWarning);
        var state = LoadState(stateJson, out var stateError, out var stateWarning);
        return new LoadedAppData(settings, state, settingsError, settingsWarning, stateError, stateWarning);
    }

    /// <summary>Loads the settings like <see cref="LoadSettings(out string?, out string?)"/>, without the warning.</summary>
    public AppSettings LoadSettings(out string? error) => LoadSettings(out error, out _);

    /// <summary>
    /// Loads the settings. A missing file gives empty settings without an error. A damaged file is set aside
    /// (renamed to ….corrupt-yyyyMMdd-HHmmss) and empty settings come back with the description of the error. A file of
    /// version 2 (0.1.1–0.3.0) is converted to version 3 and a copy of it is kept as ….v2-yyyyMMdd-HHmmss, with a warning
    /// (docs/rozbor_m3b.md, 3.6). A file of another older version – version 1 of StorageFerry 0.1.0 – is set aside as
    /// ….vN-yyyyMMdd-HHmmss with a warning: empty settings come back, from version 1 with its language (docs/rozbor_m1b.md,
    /// 3). A file of a newer version stays and is an error (<see cref="NewerAppDataException"/>), as well as a file that
    /// cannot be opened; the application uses <see cref="LoadAsync"/>.
    /// </summary>
    public AppSettings LoadSettings(out string? error, out string? warning) => LoadSettings(ReadText(SettingsPath), out error, out warning);

    private AppSettings LoadSettings(string? json, out string? error, out string? warning)
    {
        var loaded = Load<AppSettings>(SettingsPath, json, AppSettings.CurrentSchemaVersion);
        error = loaded.Error;
        warning = loaded.Warning;

        var settings = loaded.Data ?? new AppSettings();
        if (AppLanguage.FromCode(loaded.Version1Language) is { } language)
            settings.Language = language.Code;

        settings.Normalize();
        // Data of version 2 are of version 3 in memory, so the next save writes version 3 even when the copy failed.
        settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
        if (loaded.Converted)
            TrySave(SettingsPath, settings);
        return settings;
    }

    /// <summary>Writes settings.json through a temporary file, so a crash leaves the previous file whole.</summary>
    public void SaveSettings(AppSettings settings) => Save(SettingsPath, settings);

    /// <summary>Loads the state like <see cref="LoadState(out string?, out string?)"/>, without the warning.</summary>
    public SyncStateData LoadState(out string? error) => LoadState(out error, out _);

    /// <summary>Loads the state of the files; missing, damaged and other versions are handled as in <see cref="LoadSettings(out string?, out string?)"/>.</summary>
    public SyncStateData LoadState(out string? error, out string? warning) => LoadState(ReadText(StatePath), out error, out warning);

    private SyncStateData LoadState(string? json, out string? error, out string? warning)
    {
        var loaded = Load<SyncStateData>(StatePath, json, SyncStateData.CurrentSchemaVersion);
        error = loaded.Error;
        warning = loaded.Warning;

        var state = loaded.Data ?? new SyncStateData();
        state.Normalize();
        state.SchemaVersion = SyncStateData.CurrentSchemaVersion;
        if (loaded.Converted)
            TrySave(StatePath, state);
        return state;
    }

    public void SaveState(SyncStateData state) => Save(StatePath, state);

    /// <summary>
    /// Reads only the code of the language from settings.json of any version. It runs when the application starts,
    /// before the lock of the single instance is taken, so it never renames or writes anything; any problem gives null.
    /// A file that another program holds is tried again for <see cref="LanguageTimeout"/>, on the calling thread.
    /// </summary>
    public string? TryReadLanguage()
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (!File.Exists(SettingsPath))
                    return null;

                using var stream = FileOps.OpenShared(SettingsPath);
                using var document = JsonDocument.Parse(stream);
                return LanguageOf(document.RootElement);
            }
            catch (JsonException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (clock.Elapsed >= LanguageTimeout)
                    return null;
            }

            Thread.Sleep(OpenPause);
        }
    }

    /// <summary>Version of the schema that is converted to the current one: settings.json and state.json of 0.1.1–0.3.0.</summary>
    internal const int ConvertedVersion = 2;

    private async Task<string?> ReadAsync(string path, IProgress<string>? waiting, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var told = false;
        while (true)
        {
            try
            {
                return ReadText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (clock.Elapsed >= OpenTimeout)
                    throw new AppDataUnavailableException(path, ex);
            }

            if (!told)
                waiting?.Report(Path.GetFileName(path));
            told = true;
            await Task.Delay(OpenPause, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The text of the file, or null when there is none. It is read with shared access, so a program that has the file
    /// open and lets others read it is no obstacle. Such a program may be just writing it, and half of a file looks
    /// damaged: a text that is not JSON counts only when nobody can be writing, otherwise it is an error and the caller
    /// tries again.
    /// </summary>
    private static string? ReadText(string path)
    {
        if (!File.Exists(path))
            return null;

        using (var shared = new StreamReader(FileOps.OpenShared(path), Encoding.UTF8))
        {
            var text = shared.ReadToEnd();
            if (IsJson(text))
                return text;
        }

        using var alone = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), Encoding.UTF8);
        return alone.ReadToEnd();
    }

    private static bool IsJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static Loaded<T> Load<T>(string path, string? json, int currentVersion) where T : class
    {
        if (json is null)
            return new Loaded<T>(null, null, null, null);

        ThrowIfNewer(path, json, currentVersion);
        try
        {
            using (var document = JsonDocument.Parse(json))
            {
                var root = document.RootElement;
                if (SchemaVersionOf(root) is { } version && version != currentVersion)
                {
                    if (version == ConvertedVersion)
                        return Convert<T>(path, json);

                    var language = version == 1 ? LanguageOf(root) : null;
                    var (message, failed) = SetAsideOtherVersion(path, version);
                    return failed
                        ? new Loaded<T>(null, message, null, language)
                        : new Loaded<T>(null, null, message, language);
                }
            }

            return new Loaded<T>(JsonSerializer.Deserialize<T>(json, JsonOptions), null, null, null);
        }
        catch (JsonException ex)
        {
            return new Loaded<T>(null, SetAsideDamaged(path, ex.Message), null, null);
        }
    }

    /// <summary>Only reads the version; a text that is not JSON has none, it is damaged.</summary>
    private static void ThrowIfNewer(string path, string? json, int currentVersion)
    {
        if (json is null)
            return;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (SchemaVersionOf(document.RootElement) > currentVersion)
                throw new NewerAppDataException(path);
        }
        catch (JsonException)
        {
            // Set aside later as damaged.
        }
    }

    /// <summary>
    /// A file of version 2 (docs/rozbor_m3b.md, 3.6): version 3 only adds the managed folders, so the content is read as it
    /// is. First a copy of the file is kept next to it (….v2-yyyyMMdd-HHmmss) for a return to an older StorageFerry, which
    /// sets aside a file of version 3; then the caller saves the data as version 3. When the copy cannot be made, the data
    /// are used, the file stays as it is until the next save and the error says so.
    /// </summary>
    private static Loaded<T> Convert<T>(string path, string json) where T : class
    {
        var data = JsonSerializer.Deserialize<T>(json, JsonOptions);
        var fileName = Path.GetFileName(path);
        try
        {
            var copy = CopyAside(path, "v" + ConvertedVersion.ToString(CultureInfo.InvariantCulture));
            return new Loaded<T>(data, null, TextFormat.Format(Strings.AppData_ConvertedToVersion3, fileName, copy), null, Converted: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Loaded<T>(data, TextFormat.Format(Strings.AppData_ConvertCopyFailed, fileName, ex.Message), null, null);
        }
    }

    /// <summary>Saves converted data; when it fails, the file stays of version 2 and the next start converts it again.</summary>
    private static void TrySave<T>(string path, T data)
    {
        try
        {
            Save(path, data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The data are in memory; the next save of the application writes them.
        }
    }

    /// <summary>
    /// Version of the schema written in the file: 1 when the object has none (StorageFerry 0.1.0 always wrote it, but a
    /// hand-made file may not). Null when it cannot be read – the deserialization then reports the damage.
    /// </summary>
    private static int? SchemaVersionOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        if (!root.TryGetProperty(nameof(AppSettings.SchemaVersion), out var version))
            return 1;
        return version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) ? number : null;
    }

    private static string? LanguageOf(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty(nameof(AppSettings.Language), out var language)
        && language.ValueKind == JsonValueKind.String
            ? language.GetString()
            : null;

    /// <summary>Renames a damaged file so that the next save does not overwrite its content; returns the message.</summary>
    private static string SetAsideDamaged(string path, string reason)
    {
        var fileName = Path.GetFileName(path);
        try
        {
            var backup = MoveAside(path, "corrupt");
            return TextFormat.Format(Strings.AppData_FileDamagedSaved, fileName, reason, backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return TextFormat.Format(Strings.AppData_FileDamaged, fileName, reason);
        }
    }

    /// <summary>Renames a file of another version of the schema; returns the message and whether the renaming failed.</summary>
    private static (string Message, bool Failed) SetAsideOtherVersion(string path, int version)
    {
        var fileName = Path.GetFileName(path);
        try
        {
            var backup = MoveAside(path, "v" + version.ToString(CultureInfo.InvariantCulture));
            return version == 1
                ? (TextFormat.Format(Strings.AppData_Version1SetAside, fileName, backup), false)
                : (TextFormat.Format(Strings.AppData_UnknownVersionSetAside, fileName, version, backup), false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (TextFormat.Format(Strings.AppData_SetAsideFailed, fileName, ex.Message), true);
        }
    }

    /// <summary>Renames the file to "file.mark-yyyyMMdd-HHmmss" next to it (with "-2", "-3" … when taken); returns the new path.</summary>
    private static string MoveAside(string path, string mark)
    {
        var backup = AsideName(path, mark);
        File.Move(path, backup);
        return backup;
    }

    /// <summary>Copies the file to "file.mark-yyyyMMdd-HHmmss" next to it; the file itself stays. Returns the path of the copy.</summary>
    private static string CopyAside(string path, string mark)
    {
        var copy = AsideName(path, mark);
        File.Copy(path, copy, overwrite: false);
        return copy;
    }

    private static string AsideName(string path, string mark)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var name = $"{path}.{mark}-{stamp}";
        for (var i = 2; File.Exists(name) || Directory.Exists(name); i++)
            name = $"{path}.{mark}-{stamp}-{i.ToString(CultureInfo.InvariantCulture)}";
        return name;
    }

    private static void Save<T>(string path, T data)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data, JsonOptions), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Result of loading: the data, or the error (dialog) or the warning (log) of a file that was set aside or converted;
    /// <paramref name="Converted"/> = a file of version 2 whose copy was kept, to be saved as version 3.
    /// </summary>
    private sealed record Loaded<T>(T? Data, string? Error, string? Warning, string? Version1Language, bool Converted = false) where T : class;
}
