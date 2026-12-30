// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// settings.json and state.json version 3 (docs/rozbor_m1b.md, 2.6 and 3; docs/rozbor_m3b.md, 3.6) and the conversion of
/// version 2, always in a temporary folder.
/// </summary>
public sealed class AppDataStoreTests : IDisposable
{
    /// <summary>settings.json as StorageFerry 0.1.1–0.3.0 wrote it (version 2, temporary mode of 0.1.2).</summary>
    private const string Version2Settings = """
        {
          "SchemaVersion": 2,
          "Language": "cs",
          "FolderNames": { "ServerBackup": "Záloha", "Current": "Aktuální", "Working": "Pracovní", "Backup": "Záloha", "Archive": "Archiv" },
          "Groups": [
            {
              "Id": "0b5d7c2e-1f43-4a8e-9c61-3d2e8f7a9b10",
              "Name": "UKÁZKA 1",
              "ServerRoot": "\\\\server\\firma\\UKÁZKA 1",
              "PcRoot": "D:\\Úkoly\\UKÁZKA 1",
              "NasRoot": "",
              "Files": [ { "Id": "6f1c2a0e-3b7d-4c55-9a51-0d2b8f1e7a42", "IsActive": true, "DisplayName": "Seznam", "FileName": "Seznam nářadí.ods" } ]
            }
          ],
          "AutoSyncToNas": false,
          "AutoSyncDelayMinutes": 7,
          "WorkingFoldersOnNas": true
        }
        """;

    private const string Version2State = """
        { "SchemaVersion": 2, "Files": { "6f1c2a0e-3b7d-4c55-9a51-0d2b8f1e7a42": { "BaseHash": "ABC", "ServerLength": 42, "ServerLastWriteUtc": "2026-11-22T13:00:00Z" } } }
        """;

    /// <summary>settings.json as StorageFerry 0.1.0 wrote it.</summary>
    private const string Version1Settings = """
        {
          "SchemaVersion": 1,
          "Language": "cs",
          "Files": [ { "Id": "6f1c2a0e-3b7d-4c55-9a51-0d2b8f1e7a42", "IsActive": true, "DisplayName": "Seznam", "ServerPath": "\\\\server\\Sklep\\Seznam.ods", "PcPath": "D:\\Úkoly\\Seznam.ods", "NasPath": "" } ],
          "DefaultPcFolder": "D:\\Úkoly",
          "ArchiveFolder": "D:\\Archiv",
          "NasVersionsToKeep": 30,
          "AutoSyncToNas": true,
          "AutoSyncDelayMinutes": 7
        }
        """;

    private const string Version1State = """
        { "SchemaVersion": 1, "Files": { "6f1c2a0e-3b7d-4c55-9a51-0d2b8f1e7a42": { "BaseHash": "ABC", "ServerLength": 42 } } }
        """;

    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private AppDataStore Store => new(_ws.AppData);

    [Fact]
    public void RoundTrip_KeepsGroupsFilesNamesAndCzechCharactersReadable()
    {
        var group = _ws.CreateGroup("UKÁZKA 1", true, "Seznam nářadí & květin.ods");
        group.Files[0].DisplayName = "Žluťoučký seznam";
        group.ManagedFolders.Add(new ManagedFolder { Name = "Výkresy & fotky" });
        var settings = TempWorkspace.CreateSettings(group);
        settings.Language = "cs";
        settings.FolderNames = FolderNames.Defaults(AppLanguage.Czech);
        settings.AutoSyncToNas = true;
        settings.AutoSyncDelayMinutes = 7;
        Store.SaveSettings(settings);

        var json = File.ReadAllText(Store.SettingsPath);
        var loaded = Store.LoadSettings(out var error, out var warning);

        Assert.Contains("Žluťoučký seznam", json);
        Assert.Contains("nářadí & květin", json);
        Assert.Contains("\"Aktuální\"", json);
        Assert.Contains("\"Výkresy & fotky\"", json);
        Assert.Contains("\"SchemaVersion\": 3", json);
        Assert.Null(error);
        Assert.Null(warning);
        var loadedGroup = Assert.Single(loaded.Groups);
        var folder = Assert.Single(loadedGroup.ManagedFolders);
        Assert.Equal(group.ManagedFolders[0].Id, folder.Id);
        Assert.Equal("Výkresy & fotky", folder.Name);
        Assert.Equal(group.Id, loadedGroup.Id);
        Assert.Equal("UKÁZKA 1", loadedGroup.Name);
        Assert.Equal(group.ServerRoot, loadedGroup.ServerRoot);
        Assert.Equal(group.PcRoot, loadedGroup.PcRoot);
        Assert.Equal(group.NasRoot, loadedGroup.NasRoot);
        var file = Assert.Single(loadedGroup.Files);
        Assert.Equal(group.Files[0].Id, file.Id);
        Assert.Equal("Žluťoučký seznam", file.DisplayName);
        Assert.Equal("Seznam nářadí & květin.ods", file.FileName);
        Assert.Equal("Archiv", loaded.FolderNames!.Archive);
        Assert.Equal("cs", loaded.Language);
        Assert.True(loaded.AutoSyncToNas);
        Assert.Equal(7, loaded.AutoSyncDelayMinutes);
        Assert.False(loaded.WorkingFoldersOnNas);
    }

    [Fact]
    public void RoundTrip_KeepsTemporaryMode()
    {
        Store.SaveSettings(new AppSettings { WorkingFoldersOnNas = true });

        var json = File.ReadAllText(Store.SettingsPath);
        var loaded = Store.LoadSettings(out var error, out var warning);

        Assert.Contains("\"WorkingFoldersOnNas\": true", json);
        Assert.Contains("\"SchemaVersion\": 3", json);
        Assert.Null(error);
        Assert.Null(warning);
        Assert.True(loaded.WorkingFoldersOnNas);
    }

    /// <summary>settings.json of version 0.1.1 has no temporary mode: it is off (docs/rozbor_m1c.md, 2).</summary>
    [Fact]
    public void SettingsWithoutTemporaryMode_HaveItOff()
    {
        File.WriteAllText(Store.SettingsPath, """{ "SchemaVersion": 2, "Language": "cs", "Groups": [], "AutoSyncToNas": true }""");

        var loaded = Store.LoadSettings(out var error, out _);

        Assert.Null(error);
        Assert.False(loaded.WorkingFoldersOnNas);
        Assert.True(loaded.AutoSyncToNas);
    }

    /// <summary>Looking for new versions is on until the user switches it off (docs/rozbor_m5.md, 5.1): missing up to 0.4.2.</summary>
    [Fact]
    public void Settings_CheckForUpdatesUnlessSwitchedOff()
    {
        File.WriteAllText(Store.SettingsPath, """{ "SchemaVersion": 3, "Language": "cs", "Groups": [] }""");
        Assert.True(Store.LoadSettings(out var error, out var warning).CheckForUpdates);
        Assert.Null(error);
        Assert.Null(warning);

        Store.SaveSettings(new AppSettings { CheckForUpdates = false });
        Assert.Contains("\"CheckForUpdates\": false", File.ReadAllText(Store.SettingsPath));
        Assert.False(Store.LoadSettings(out error, out _).CheckForUpdates);
        Assert.Null(error);
    }

    // ---------- Conversion of version 2 (docs/rozbor_m3b.md, 3.6) ----------

    [Fact]
    public void Version2Settings_IsConvertedAndACopyIsKept()
    {
        File.WriteAllText(Store.SettingsPath, Version2Settings);

        var settings = Store.LoadSettings(out var error, out var warning);

        Assert.Null(error);
        var copy = Assert.Single(Directory.GetFiles(_ws.AppData, "settings.json.v2-*"));
        Assert.Matches(@"settings\.json\.v2-\d{8}-\d{6}$", copy);
        Assert.Equal(Version2Settings, File.ReadAllText(copy));
        Assert.Equal(TextFormat.Format(Strings.AppData_ConvertedToVersion3, AppDataStore.SettingsFileName, copy), warning);

        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal("cs", settings.Language);
        Assert.Equal("Archiv", settings.FolderNames!.Archive);
        Assert.True(settings.WorkingFoldersOnNas);
        Assert.Equal(7, settings.AutoSyncDelayMinutes);
        var group = Assert.Single(settings.Groups);
        Assert.Equal(Guid.Parse("0b5d7c2e-1f43-4a8e-9c61-3d2e8f7a9b10"), group.Id);
        Assert.Equal(@"\\server\firma\UKÁZKA 1", group.ServerRoot);
        Assert.Empty(group.ManagedFolders);
        var file = Assert.Single(group.Files);
        Assert.Equal(Guid.Parse("6f1c2a0e-3b7d-4c55-9a51-0d2b8f1e7a42"), file.Id);
        Assert.Equal("Seznam nářadí.ods", file.FileName);

        var json = File.ReadAllText(Store.SettingsPath);
        Assert.Contains("\"SchemaVersion\": 3", json);
        Assert.Contains("\"ManagedFolders\": []", json);
    }

    [Fact]
    public void Version2Settings_AfterConversion_LoadsWithoutWarningAndNoOtherCopy()
    {
        File.WriteAllText(Store.SettingsPath, Version2Settings);
        Store.LoadSettings(out _, out _);

        var settings = Store.LoadSettings(out var error, out var warning);

        Assert.Null(error);
        Assert.Null(warning);
        Assert.Equal("UKÁZKA 1", Assert.Single(settings.Groups).Name);
        Assert.Single(Directory.GetFiles(_ws.AppData, "settings.json.v2-*"));
    }

    [Fact]
    public void Version2State_IsConvertedAndACopyIsKept()
    {
        File.WriteAllText(Store.StatePath, Version2State);

        var state = Store.LoadState(out var error, out var warning);

        Assert.Null(error);
        var copy = Assert.Single(Directory.GetFiles(_ws.AppData, "state.json.v2-*"));
        Assert.Equal(Version2State, File.ReadAllText(copy));
        Assert.Equal(TextFormat.Format(Strings.AppData_ConvertedToVersion3, AppDataStore.StateFileName, copy), warning);
        Assert.Equal(SyncStateData.CurrentSchemaVersion, state.SchemaVersion);
        var record = state.Get(Guid.Parse("6f1c2a0e-3b7d-4c55-9a51-0d2b8f1e7a42"));
        Assert.True(record.HasBase);
        Assert.Equal(42, record.ServerLength);
        Assert.Empty(state.Folders);
        Assert.Null(state.LogHeight);

        var json = File.ReadAllText(Store.StatePath);
        Assert.Contains("\"SchemaVersion\": 3", json);
        Assert.Contains("\"Folders\": {}", json);
    }

    /// <summary>
    /// When the copy of version 2 cannot be made, the data are used and the file stays as it is: the error says so and the
    /// next save writes version 3. Windows only – the copy is stopped by a rule that denies creating files in the folder.
    /// </summary>
    [Fact]
    public void Version2_CopyThatFails_IsAnErrorAndTheDataAreUsed()
    {
        if (!OperatingSystem.IsWindows())
            return;

        File.WriteAllText(Store.SettingsPath, Version2Settings);
        var folder = new DirectoryInfo(_ws.AppData);
        var security = folder.GetAccessControl();
        var deny = new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
            System.Security.AccessControl.FileSystemRights.CreateFiles,
            System.Security.AccessControl.AccessControlType.Deny);
        security.AddAccessRule(deny);
        folder.SetAccessControl(security);
        AppSettings settings;
        string? error;
        string? warning;
        try
        {
            settings = Store.LoadSettings(out error, out warning);
        }
        finally
        {
            security.RemoveAccessRule(deny);
            folder.SetAccessControl(security);
        }

        Assert.Null(warning);
        Assert.NotNull(error);
        Assert.StartsWith(TextFormat.Format(Strings.AppData_ConvertCopyFailed, AppDataStore.SettingsFileName, "\u0001").Split('\u0001')[0], error);
        Assert.Empty(Directory.GetFiles(_ws.AppData, "settings.json.v2-*"));
        Assert.Equal(Version2Settings, File.ReadAllText(Store.SettingsPath));
        Assert.Equal("UKÁZKA 1", Assert.Single(settings.Groups).Name);
        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);

        Store.SaveSettings(settings);
        Assert.Contains("\"SchemaVersion\": 3", File.ReadAllText(Store.SettingsPath));
    }

    [Fact]
    public void Version2Damaged_IsSetAsideAsDamagedWithoutCopy()
    {
        const string Damaged = """{ "SchemaVersion": 2, "Groups": 5 }""";
        File.WriteAllText(Store.SettingsPath, Damaged);

        var settings = Store.LoadSettings(out var error, out var warning);

        Assert.NotNull(error);
        Assert.Null(warning);
        Assert.Empty(settings.Groups);
        Assert.Empty(Directory.GetFiles(_ws.AppData, "settings.json.v2-*"));
        Assert.Equal(Damaged, File.ReadAllText(Assert.Single(Directory.GetFiles(_ws.AppData, "settings.json.corrupt-*"))));
    }

    [Fact]
    public void Save_WritesUtf8WithoutBomAndLeavesNoTemporaryFile()
    {
        Store.SaveSettings(new AppSettings());
        Store.SaveState(new SyncStateData());

        Assert.NotEqual(0xEF, File.ReadAllBytes(Store.SettingsPath)[0]);
        Assert.Equal(
            new[] { AppDataStore.SettingsFileName, AppDataStore.StateFileName },
            Directory.GetFiles(_ws.AppData).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Load_MissingFolder_ReturnsEmptyWithoutErrorAndSaveCreatesIt()
    {
        var folder = Path.Combine(_ws.Root, "not-yet", "StorageFerry");
        var store = new AppDataStore(folder);

        var settings = store.LoadSettings(out var settingsError, out var settingsWarning);
        var state = store.LoadState(out var stateError, out var stateWarning);

        Assert.Null(settingsError);
        Assert.Null(settingsWarning);
        Assert.Null(stateError);
        Assert.Null(stateWarning);
        Assert.Empty(settings.Groups);
        Assert.Null(settings.FolderNames);
        Assert.Empty(state.Files);
        Assert.False(Directory.Exists(folder));

        store.SaveSettings(settings);

        Assert.True(File.Exists(Path.Combine(folder, AppDataStore.SettingsFileName)));
    }

    [Fact]
    public void Version1Settings_IsSetAsideWithWarningAndLanguageIsKept()
    {
        File.WriteAllText(Store.SettingsPath, Version1Settings);

        var settings = Store.LoadSettings(out var error, out var warning);

        Assert.Null(error);
        Assert.False(File.Exists(Store.SettingsPath));
        var aside = Assert.Single(Directory.GetFiles(_ws.AppData, "settings.json.v1-*"));
        Assert.Matches(@"settings\.json\.v1-\d{8}-\d{6}$", aside);
        Assert.Equal(Version1Settings, File.ReadAllText(aside));
        Assert.Equal(TextFormat.Format(Strings.AppData_Version1SetAside, AppDataStore.SettingsFileName, aside), warning);
        Assert.Empty(settings.Groups);
        Assert.Equal("cs", settings.Language);
        Assert.False(settings.AutoSyncToNas);
        Assert.Equal(5, settings.AutoSyncDelayMinutes);
    }

    [Fact]
    public void Version1State_IsSetAsideWithWarning()
    {
        File.WriteAllText(Store.StatePath, Version1State);

        var state = Store.LoadState(out var error, out var warning);

        Assert.Null(error);
        Assert.Empty(state.Files);
        var aside = Assert.Single(Directory.GetFiles(_ws.AppData, "state.json.v1-*"));
        Assert.Equal(TextFormat.Format(Strings.AppData_Version1SetAside, AppDataStore.StateFileName, aside), warning);
        Assert.Equal(Version1State, File.ReadAllText(aside));
    }

    [Fact]
    public void FileWithoutSchemaVersion_IsVersion1()
    {
        File.WriteAllText(Store.SettingsPath, """{ "Language": "de", "Files": [] }""");

        var settings = Store.LoadSettings(out _, out var warning);

        Assert.NotNull(warning);
        Assert.Equal("de", settings.Language);
        Assert.Single(Directory.GetFiles(_ws.AppData, "settings.json.v1-*"));
    }

    [Fact]
    public void Version1WithUnknownLanguage_GivesEnglish()
    {
        File.WriteAllText(Store.SettingsPath, """{ "SchemaVersion": 1, "Language": "fr" }""");

        Assert.Equal(AppLanguage.Default.Code, Store.LoadSettings(out _, out _).Language);
    }

    [Fact]
    public void UnknownVersion_IsSetAsideSoItIsNotOverwritten()
    {
        const string Unknown = """{ "SchemaVersion": 0, "Language": "de", "Something": [] }""";
        File.WriteAllText(Store.SettingsPath, Unknown);

        var settings = Store.LoadSettings(out var error, out var warning);

        Assert.Null(error);
        var aside = Assert.Single(Directory.GetFiles(_ws.AppData, "settings.json.v0-*"));
        Assert.Equal(Unknown, File.ReadAllText(aside));
        Assert.Equal(TextFormat.Format(Strings.AppData_UnknownVersionSetAside, AppDataStore.SettingsFileName, 0, aside), warning);
        Assert.Equal(AppLanguage.Default.Code, settings.Language);
    }

    /// <summary>A file of a newer StorageFerry is never set aside, whoever loads it (docs/rozbor_m5.md, 7); its language is known for the message.</summary>
    [Fact]
    public void NewerVersion_IsAnErrorAndTheFileStays()
    {
        const string Newer = """{ "SchemaVersion": 4, "Language": "de", "Something": [] }""";
        File.WriteAllText(Store.SettingsPath, Newer);
        File.WriteAllText(Store.StatePath, Newer);

        Assert.Equal(Store.SettingsPath, Assert.Throws<NewerAppDataException>(() => Store.LoadSettings(out _)).FilePath);
        Assert.Equal(Store.StatePath, Assert.Throws<NewerAppDataException>(() => Store.LoadState(out _)).FilePath);
        Assert.Equal("de", Store.TryReadLanguage());

        Assert.Equal([Store.SettingsPath, Store.StatePath], Directory.GetFiles(_ws.AppData).Order(StringComparer.Ordinal));
        Assert.Equal((Newer, Newer), (File.ReadAllText(Store.SettingsPath), File.ReadAllText(Store.StatePath)));
    }

    [Fact]
    public void SetAsideTwiceInOneSecond_KeepsBothCopies()
    {
        File.WriteAllText(Store.SettingsPath, """{ "SchemaVersion": 1, "Language": "cs" }""");
        Store.LoadSettings(out _, out _);
        File.WriteAllText(Store.SettingsPath, """{ "SchemaVersion": 1, "Language": "de" }""");
        Store.LoadSettings(out _, out _);

        var contents = Directory.GetFiles(_ws.AppData, "settings.json.v1-*").Select(File.ReadAllText).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { """{ "SchemaVersion": 1, "Language": "cs" }""", """{ "SchemaVersion": 1, "Language": "de" }""" }, contents);
    }

    [Fact]
    public void SetAsideThatFails_IsAnErrorAndTheFileStays()
    {
        File.WriteAllText(Store.SettingsPath, Version1Settings);
        string? error;
        AppSettings settings;
        using (new FileStream(Store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            settings = Store.LoadSettings(out error, out _);

        Assert.NotNull(error);
        Assert.StartsWith(TextFormat.Format(Strings.AppData_SetAsideFailed, AppDataStore.SettingsFileName, "\u0001").Split('\u0001')[0], error);
        Assert.True(File.Exists(Store.SettingsPath));
        Assert.Empty(settings.Groups);
        Assert.Equal("cs", settings.Language);
    }

    [Theory]
    [InlineData("{ tohle není JSON")]
    [InlineData("")]
    [InlineData("{ \"SchemaVersion\": 3, \"AutoSyncDelayMinutes\": \"hodně\" }")]
    [InlineData("{ \"SchemaVersion\": \"3\" }")]
    [InlineData("{ \"SchemaVersion\": 3, \"Groups\": 5 }")]
    [InlineData("{ \"SchemaVersion\": 3, \"Groups\": [ { \"ManagedFolders\": 5 } ] }")]
    public void CorruptedSettings_IsSetAsideAndReported(string content)
    {
        File.WriteAllText(Store.SettingsPath, content);

        var loaded = Store.LoadSettings(out var error, out var warning);

        Assert.Empty(loaded.Groups);
        Assert.Null(warning);
        Assert.False(File.Exists(Store.SettingsPath));
        var backup = Assert.Single(Directory.GetFiles(_ws.AppData, "settings.json.corrupt-*"));
        Assert.Equal(content, File.ReadAllText(backup));
        // The technical reason {1} comes from System.Text.Json; the rest of the message is the text of the key.
        var (beforeReason, afterReason) = AroundReason(Strings.AppData_FileDamagedSaved, AppDataStore.SettingsFileName, backup);
        Assert.NotNull(error);
        Assert.StartsWith(beforeReason, error);
        Assert.EndsWith(afterReason, error);
    }

    private static (string Before, string After) AroundReason(string text, string fileName, string backup)
    {
        const string Marker = "\u0001";
        var parts = TextFormat.Format(text, fileName, Marker, backup).Split(Marker);
        return (parts[0], parts[1]);
    }

    [Fact]
    public void CorruptedState_IsSetAsideAndReported()
    {
        File.WriteAllText(Store.StatePath, "[1, 2");

        var loaded = Store.LoadState(out var error, out var warning);

        Assert.NotNull(error);
        Assert.Null(warning);
        Assert.Empty(loaded.Files);
        Assert.Single(Directory.GetFiles(_ws.AppData, "state.json.corrupt-*"));
    }

    [Fact]
    public void SecondCorruptionInSameSecond_KeepsBothCopies()
    {
        File.WriteAllText(Store.SettingsPath, "první");
        Store.LoadSettings(out _);
        File.WriteAllText(Store.SettingsPath, "druhý");
        Store.LoadSettings(out _);

        var contents = Directory.GetFiles(_ws.AppData, "settings.json.corrupt-*").Select(File.ReadAllText).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "druhý", "první" }, contents);
    }

    [Fact]
    public void Load_NullsFromHandEditedFile_AreReplaced()
    {
        File.WriteAllText(Store.SettingsPath, """
            {
              "SchemaVersion": 3,
              "Language": null,
              "FolderNames": { "ServerBackup": null, "Current": "Aktuální", "Working": null, "Backup": null, "Archive": null },
              "Groups": [
                null,
                { "Name": null, "ServerRoot": null, "PcRoot": null, "NasRoot": null, "Files": [ null, { "DisplayName": null, "FileName": null } ], "ManagedFolders": [ null, { "Name": null } ] },
                { "Files": null, "ManagedFolders": null }
              ]
            }
            """);
        File.WriteAllText(Store.StatePath, """{ "SchemaVersion": 3, "Files": null, "Folders": null }""");

        var settings = Store.LoadSettings(out var settingsError, out var settingsWarning);
        var state = Store.LoadState(out var stateError, out var stateWarning);

        Assert.Null(settingsError);
        Assert.Null(settingsWarning);
        Assert.Null(stateError);
        Assert.Null(stateWarning);
        Assert.Equal(AppLanguage.Default.Code, settings.Language);
        Assert.Equal(string.Empty, settings.FolderNames!.ServerBackup);
        Assert.Equal("Aktuální", settings.FolderNames.Current);
        Assert.Equal(2, settings.Groups.Count);
        var group = settings.Groups[0];
        Assert.Equal(string.Empty, group.Name);
        Assert.Equal(string.Empty, group.ServerRoot);
        Assert.False(group.HasNasRoot);
        var file = Assert.Single(group.Files);
        Assert.Equal(string.Empty, file.DisplayName);
        Assert.Equal(string.Empty, file.FileName);
        Assert.Equal(string.Empty, Assert.Single(group.ManagedFolders).Name);
        Assert.Empty(settings.Groups[1].Files);
        Assert.Empty(settings.Groups[1].ManagedFolders);
        Assert.Empty(state.Files);
        Assert.Empty(state.Folders);
    }

    [Fact]
    public void Load_NullsInStateOfFolders_AreDropped()
    {
        var id = Guid.NewGuid();
        File.WriteAllText(Store.StatePath, $$"""
            {
              "SchemaVersion": 3,
              "Folders": {
                "{{Guid.NewGuid()}}": null,
                "{{id}}": { "Files": { "Fotky\\a.jpg": null, "": { "Hash": "ABC" }, "Fotky\\b.jpg": { "Hash": "DEF" } } }
              }
            }
            """);

        var state = Store.LoadState(out var error, out var warning);

        Assert.Null(error);
        Assert.Null(warning);
        var folder = Assert.Single(state.Folders);
        Assert.Equal(id, folder.Key);
        Assert.Equal(@"Fotky\b.jpg", Assert.Single(folder.Value.Files).Key);
    }

    /// <summary>A newer StorageFerry may add a value without another version of the schema, as 0.3.2 did with LogHeight.</summary>
    [Fact]
    public void Load_UnknownPropertiesAreIgnored()
    {
        File.WriteAllText(Store.SettingsPath, """{ "SchemaVersion": 3, "Language": "de", "Note": "ručně", "Future": [1, 2] }""");
        File.WriteAllText(Store.StatePath, """{ "SchemaVersion": 3, "Future": 237, "LogHeight": 150 }""");

        var settings = Store.LoadSettings(out var error, out var warning);
        var state = Store.LoadState(out var stateError, out var stateWarning);

        Assert.Null(error);
        Assert.Null(warning);
        Assert.Equal("de", settings.Language);
        Assert.Null(stateError);
        Assert.Null(stateWarning);
        Assert.Equal(150, state.LogHeight);
    }

    [Fact]
    public void State_RoundTrip_KeepsRecords()
    {
        var state = new SyncStateData();
        var id = Guid.NewGuid();
        state.Get(id).BaseHash = "ABC";
        state.Get(id).ServerLength = 42;
        state.Get(id).ServerLastWriteUtc = new DateTime(2026, 11, 22, 13, 0, 0, DateTimeKind.Utc);
        state.Nas.LastSyncUtc = new DateTime(2026, 11, 23, 19, 33, 0, DateTimeKind.Utc);
        Store.SaveState(state);

        var loaded = Store.LoadState(out var error, out var warning);

        Assert.Null(error);
        Assert.Null(warning);
        Assert.Contains("\"SchemaVersion\": 3", File.ReadAllText(Store.StatePath));
        Assert.Contains("\"2026-11-22T13:00:00Z\"", File.ReadAllText(Store.StatePath));
        Assert.True(loaded.Get(id).HasBase);
        Assert.Equal(42, loaded.Get(id).ServerLength);
        Assert.Equal(new DateTime(2026, 11, 23, 19, 33, 0, DateTimeKind.Utc), loaded.Nas.LastSyncUtc);
    }

    /// <summary>What the application knows about its versions (docs/rozbor_m5.md, 5.1), without another version of the schema.</summary>
    [Fact]
    public void State_RoundTrip_KeepsTheVersions()
    {
        var updates = new UpdateState { LastCheckUtc = new DateTime(2026, 12, 28, 19, 30, 0, DateTimeKind.Utc), KnownVersion = "1.0.1", Installing = "1.0.1", LastRun = "1.0.0" };
        Store.SaveState(new SyncStateData { Updates = updates });

        var loaded = Store.LoadState(out var error, out var warning);

        Assert.Null(error);
        Assert.Null(warning);
        Assert.Contains("\"SchemaVersion\": 3", File.ReadAllText(Store.StatePath));
        Assert.Equal(updates, loaded.Updates);
        Assert.Equal(DateTimeKind.Utc, loaded.Updates.LastCheckUtc?.Kind);
    }

    /// <summary>state.json up to 0.4.2, or with an empty value: nothing is known about versions, the baselines stay.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("\"Updates\": null, ")]
    [InlineData("\"Updates\": {}, ")]
    [InlineData("\"Updates\": { \"LastRun\": null, \"KnownVersion\": \"nesmysl\" }, ")]
    public void State_WithoutTheVersions_KnowsNone(string updates)
    {
        File.WriteAllText(Store.StatePath, Version2State.Replace("\"SchemaVersion\": 2, ", "\"SchemaVersion\": 3, " + updates, StringComparison.Ordinal));

        var state = Store.LoadState(out var error, out var warning);

        Assert.Null(error);
        Assert.Null(warning);
        Assert.Null(state.Updates.LastRun);
        Assert.Null(state.Updates.LastCheckUtc);
        Assert.True(state.Get(Guid.Parse("6f1c2a0e-3b7d-4c55-9a51-0d2b8f1e7a42")).HasBase);
    }

    /// <summary>The height of the log set by the splitter in the main window (docs/plan.md, M3c).</summary>
    [Fact]
    public void State_RoundTrip_KeepsTheHeightOfTheLog()
    {
        Store.SaveState(new SyncStateData { LogHeight = 237 });

        var loaded = Store.LoadState(out var error, out var warning);

        Assert.Null(error);
        Assert.Null(warning);
        Assert.Contains("\"LogHeight\": 237", File.ReadAllText(Store.StatePath));
        Assert.Equal(237, loaded.LogHeight);
    }

    /// <summary>
    /// state.json without the height (StorageFerry up to 0.3.1) or with a value that is not a number: not set, the baselines
    /// stay, no other version of the schema and no copy. What is loaded can always be saved again (no infinity in JSON).
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("\"LogHeight\": null, ")]
    [InlineData("\"LogHeight\": 1e999, ")]
    public void State_WithoutTheHeightOfTheLog_HasNone(string height)
    {
        var json = Version2State.Replace("\"SchemaVersion\": 2, ", "\"SchemaVersion\": 3, " + height, StringComparison.Ordinal);
        File.WriteAllText(Store.StatePath, json);

        var state = Store.LoadState(out var error, out var warning);

        Assert.Null(error);
        Assert.Null(warning);
        Assert.Null(state.LogHeight);
        Assert.True(state.Get(Guid.Parse("6f1c2a0e-3b7d-4c55-9a51-0d2b8f1e7a42")).HasBase);
        Assert.Equal(json, File.ReadAllText(Store.StatePath));
        Assert.Equal(Store.StatePath, Assert.Single(Directory.GetFiles(_ws.AppData)));

        Store.SaveState(state);
        Assert.Null(Store.LoadState(out error).LogHeight);
        Assert.Null(error);
    }

    /// <summary>The baselines of the files in a managed folder; the relative path is found without regard to case (4.1).</summary>
    [Fact]
    public void State_RoundTrip_KeepsBaselinesOfFolders()
    {
        var state = new SyncStateData();
        var id = Guid.NewGuid();
        var folder = state.GetFolder(id);
        folder.LastDownloadUtc = new DateTime(2026, 12, 10, 18, 0, 0, DateTimeKind.Utc);
        folder.Files[@"Fotky\Rozcestí R1.jpg"] = new FolderFileBaseline
        {
            ServerLastWriteUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
            ServerLength = 1200,
            PcLastWriteUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
            PcLength = 1200,
            Hash = "ABC",
        };
        Store.SaveState(state);

        var loaded = Store.LoadState(out var error, out _);

        Assert.Null(error);
        Assert.Contains(@"""Fotky\\Rozcestí R1.jpg""", File.ReadAllText(Store.StatePath));
        var loadedFolder = loaded.FindFolder(id)!;
        Assert.Equal(new DateTime(2026, 12, 10, 18, 0, 0, DateTimeKind.Utc), loadedFolder.LastDownloadUtc);
        var baseline = loadedFolder.Find(@"FOTKY\rozcestí r1.JPG");
        Assert.NotNull(baseline);
        Assert.Equal(1200, baseline.PcLength);
        Assert.Equal("ABC", baseline.Hash);
    }

    [Fact]
    public void TryReadLanguage_ReadsSavedCode()
    {
        Store.SaveSettings(new AppSettings { Language = "de" });

        Assert.Equal("de", Store.TryReadLanguage());
    }

    [Fact]
    public void TryReadLanguage_ReadsVersion1AndChangesNothing()
    {
        File.WriteAllText(Store.SettingsPath, Version1Settings);

        Assert.Equal("cs", Store.TryReadLanguage());
        Assert.Equal(new[] { Store.SettingsPath }, Directory.GetFiles(_ws.AppData));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{ tohle není JSON")]
    [InlineData("[\"de\"]")]
    [InlineData("{ \"Language\": 7 }")]
    public void TryReadLanguage_WithoutUsableFile_GivesNullAndChangesNothing(string? content)
    {
        if (content is not null)
            File.WriteAllText(Store.SettingsPath, content);

        Assert.Null(Store.TryReadLanguage());

        Assert.Equal(content is null ? [] : new[] { Store.SettingsPath }, Directory.GetFiles(_ws.AppData));
        if (content is not null)
            Assert.Equal(content, File.ReadAllText(Store.SettingsPath));
    }

    [Fact]
    public void Paths_AreInTheGivenFolder()
    {
        Assert.Equal(Path.Combine(_ws.AppData, "settings.json"), Store.SettingsPath);
        Assert.Equal(Path.Combine(_ws.AppData, "state.json"), Store.StatePath);
        Assert.Equal(Path.Combine(_ws.AppData, "log.txt"), Store.LogPath);
    }
}
