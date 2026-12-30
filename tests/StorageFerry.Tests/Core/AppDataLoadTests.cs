// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// settings.json and state.json at the start while another program has them open (docs/rozbor_m4c.md, 11, answer 7): they
/// are read with shared access and tried again for a while; what cannot be read is an error and changes nothing.
/// </summary>
public sealed class AppDataLoadTests : IDisposable
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(20);

    private readonly TempWorkspace _ws = new();
    private readonly Names _waiting = new();

    public void Dispose() => _ws.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>It waits long enough for a file the test lets go.</summary>
    private AppDataStore Patient => new(_ws.AppData) { OpenTimeout = TimeSpan.FromSeconds(20), LanguageTimeout = TimeSpan.FromSeconds(20), OpenPause = Pause };

    /// <summary>It gives up soon a file the test never lets go.</summary>
    private AppDataStore Impatient => new(_ws.AppData) { OpenTimeout = TimeSpan.FromMilliseconds(150), LanguageTimeout = TimeSpan.FromMilliseconds(150), OpenPause = Pause };

    [Fact]
    public async Task BothFiles_AreLoadedWithTheirMessages()
    {
        SaveData();
        File.WriteAllText(Patient.StatePath, "{ tohle není JSON");

        var data = await Patient.LoadAsync(_waiting, Token);

        Assert.Equal("de", data.Settings.Language);
        Assert.Null(data.State.LogHeight);
        Assert.Equal((null, null, null), (data.SettingsError, data.SettingsWarning, data.StateWarning));
        Assert.Contains("state.json", data.StateError, StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(_ws.AppData, "state.json.corrupt-*"));
        Assert.Empty(_waiting.All);
    }

    [Fact]
    public async Task WithoutFiles_TheDataAreEmpty()
    {
        var data = await Patient.LoadAsync(_waiting, Token);

        Assert.Empty(data.Settings.Groups);
        Assert.Equal((null, null, null, null), (data.SettingsError, data.SettingsWarning, data.StateError, data.StateWarning));
        Assert.Empty(_waiting.All);
        Assert.Empty(Directory.GetFiles(_ws.AppData));
    }

    [Theory]
    [InlineData(AppDataStore.SettingsFileName)]
    [InlineData(AppDataStore.StateFileName)]
    public async Task AFileHeldForAMoment_IsWaitedFor(string fileName)
    {
        SaveData();
        var file = HeldFile.Alone(Path.Combine(_ws.AppData, fileName));

        var loading = Patient.LoadAsync(_waiting, Token);
        await Task.Delay(5 * Pause, Token);
        Assert.False(loading.IsCompleted);
        file.Dispose();
        var data = await loading;

        Assert.Equal(("de", 321d), (data.Settings.Language, data.State.LogHeight));
        Assert.Equal((null, null), (data.SettingsError, data.StateError));
        Assert.Equal(new[] { fileName }, _waiting.All);
    }

    /// <summary>Nothing changes, not even the other file: here settings.json of version 2 would be converted and copied.</summary>
    [Theory]
    [InlineData(AppDataStore.SettingsFileName)]
    [InlineData(AppDataStore.StateFileName)]
    public async Task AFileHeldTooLong_IsAnErrorAndNothingChanges(string fileName)
    {
        SaveData();
        File.WriteAllText(Impatient.SettingsPath, """{ "SchemaVersion": 2, "Language": "de", "Groups": [] }""");
        var before = Snapshot();
        var path = Path.Combine(_ws.AppData, fileName);

        using (HeldFile.Alone(path))
        {
            var error = await Assert.ThrowsAsync<AppDataUnavailableException>(() => Impatient.LoadAsync(_waiting, Token));
            Assert.Equal((path, error.InnerException!.Message), (error.FilePath, error.Message));
        }

        Assert.Equal(before, Snapshot());
        Assert.Equal(new[] { fileName }, _waiting.All);
    }

    /// <summary>
    /// A file of a newer StorageFerry (docs/rozbor_m5.md, 7): the error names it and nothing changes, not even the other
    /// file – here one that would be set aside (version 1, damaged) or converted (version 2).
    /// </summary>
    [Theory]
    [InlineData(AppDataStore.SettingsFileName, AppDataStore.StateFileName, """{ "SchemaVersion": 1 }""")]
    [InlineData(AppDataStore.SettingsFileName, AppDataStore.StateFileName, """{ "SchemaVersion": 2, "Files": {} }""")]
    [InlineData(AppDataStore.SettingsFileName, AppDataStore.StateFileName, "{ tohle není JSON")]
    [InlineData(AppDataStore.StateFileName, AppDataStore.SettingsFileName, """{ "SchemaVersion": 1 }""")]
    [InlineData(AppDataStore.StateFileName, AppDataStore.SettingsFileName, """{ "SchemaVersion": 2, "Groups": [] }""")]
    [InlineData(AppDataStore.StateFileName, AppDataStore.SettingsFileName, "{ tohle není JSON")]
    public async Task AFileOfANewerVersion_IsAnErrorAndNothingChanges(string newer, string other, string otherContent)
    {
        var path = Path.Combine(_ws.AppData, newer);
        File.WriteAllText(path, """{ "SchemaVersion": 4, "Something": [] }""");
        File.WriteAllText(Path.Combine(_ws.AppData, other), otherContent);
        var before = Snapshot();

        var error = await Assert.ThrowsAsync<NewerAppDataException>(() => Patient.LoadAsync(_waiting, Token));

        Assert.Equal(path, error.FilePath);
        Assert.Equal(before, Snapshot());
    }

    /// <summary>A program that lets others read the file is no obstacle (the shared access).</summary>
    [Fact]
    public async Task AFileOpenForWriting_IsReadAtOnce()
    {
        SaveData();
        var content = File.ReadAllText(Impatient.SettingsPath);
        using var editor = HeldFile.Writing(Impatient.SettingsPath, content);

        var data = await Impatient.LoadAsync(_waiting, Token);

        Assert.Equal("de", data.Settings.Language);
        Assert.Null(data.SettingsError);
        Assert.Empty(_waiting.All);
    }

    /// <summary>With the shared access also half of a file can be read; it must not be taken for a damaged one and set aside.</summary>
    [Fact]
    public async Task AFileJustBeingWritten_IsWaitedFor()
    {
        SaveData();
        var content = File.ReadAllText(Patient.SettingsPath);
        var editor = HeldFile.Writing(Patient.SettingsPath, content[..20]);

        var loading = Patient.LoadAsync(_waiting, Token);
        await Task.Delay(5 * Pause, Token);
        Assert.False(loading.IsCompleted);
        editor.Write(content[20..]);
        editor.Dispose();
        var data = await loading;

        Assert.Equal("de", data.Settings.Language);
        Assert.Null(data.SettingsError);
        Assert.Equal(new[] { Patient.SettingsPath, Patient.StatePath }, Directory.GetFiles(_ws.AppData));
    }

    [Fact]
    public async Task AFileLeftHalfWritten_IsAnErrorAndStays()
    {
        SaveData();
        using (HeldFile.Writing(Impatient.StatePath, "{ \"SchemaVersion\": 3, "))
            await Assert.ThrowsAsync<AppDataUnavailableException>(() => Impatient.LoadAsync(_waiting, Token));

        Assert.Equal(new[] { Impatient.SettingsPath, Impatient.StatePath }, Directory.GetFiles(_ws.AppData));
        Assert.Equal("{ \"SchemaVersion\": 3, ", File.ReadAllText(Impatient.StatePath));
    }

    /// <summary>The language is read before the window opens: a short hold must not turn the application into English.</summary>
    [Fact]
    public async Task TheLanguage_IsWaitedForShortly()
    {
        SaveData();
        var file = HeldFile.Alone(Patient.SettingsPath);

        var reading = Task.Run(Patient.TryReadLanguage, Token);
        await Task.Delay(5 * Pause, Token);
        Assert.False(reading.IsCompleted);
        file.Dispose();
        Assert.Equal("de", await reading);

        using (HeldFile.Alone(Impatient.SettingsPath))
            Assert.Null(Impatient.TryReadLanguage());
    }

    private void SaveData()
    {
        var store = new AppDataStore(_ws.AppData);
        store.SaveSettings(new AppSettings { Language = "de" });
        store.SaveState(new SyncStateData { LogHeight = 321 });
    }

    private Dictionary<string, string> Snapshot() => Directory.GetFiles(_ws.AppData).ToDictionary(path => path, File.ReadAllText);

    /// <summary>The names of the files that are waited for, recorded at once.</summary>
    private sealed class Names : IProgress<string>
    {
        private readonly List<string> _names = [];

        public IReadOnlyList<string> All
        {
            get
            {
                lock (_names)
                    return [.. _names];
            }
        }

        public void Report(string value)
        {
            lock (_names)
                _names.Add(value);
        }
    }
}
