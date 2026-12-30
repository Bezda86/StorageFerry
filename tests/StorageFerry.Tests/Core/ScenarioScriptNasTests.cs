// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Security.Cryptography;
using StorageFerry.Core;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The states of the copies on the NAS in the script of the test states (docs/rozbor_m4.md, 16): the first
/// synchronization does what the script says, the parameter -SlozkaNas writes only into a new folder, and the end of the
/// temporary mode (16.2, steps 16–18) loses nothing that was on the NAS.
/// </summary>
public sealed class ScenarioScriptNasTests : ScenarioScript
{
    private const string Sklep = "UKÁZKA 1";

    /// <summary>A folder in the place of one on the real NAS, outside of the folder of the test states.</summary>
    private string OnNas => Path.Combine(Ws.Nas, "M4-zkouska");

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>The contents of all files under the folder, without the locks and the temporary files of the application.</summary>
    private static HashSet<string> Contents(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(path => !LockDetector.IsLockFileName(Path.GetFileName(path)) && !TempFiles.IsTempFileName(Path.GetFileName(path)))
            .Select(Hash)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>The backups of the file on the NAS, in Backup or – in the first days of a year – already in Archive.</summary>
    private static List<string> Backups(string group, string name) =>
        new[] { "Záloha", "Archiv" }
            .Select(folder => Path.Combine(group, folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, name + " *", SearchOption.AllDirectories))
            .ToList();

    private static async Task<(NasSyncResult Result, List<string> Log)> SyncAsync(AppSettings settings, SyncStateData state)
    {
        var log = new AppLog(null);
        var lines = new List<string>();
        log.EntryAdded += (_, entry) => lines.Add(entry.Message);
        var result = await new NasSyncService().SyncAsync(settings, state, new FakeDriveLookup(), log, () => { }, NasSyncTrigger.Manual, cancellationToken: TestContext.Current.CancellationToken);
        return (result, lines);
    }

    /// <summary>Every row of the table in 16.1, then the second synchronization that changes nothing (16.2, steps 1 and 2).</summary>
    [Fact]
    public async Task Script_TheFirstSync_DoesWhatTheScriptSays()
    {
        var (exitCode, output) = RunScript("-Slozka", Target);
        Assert.True(exitCode == 0, output);
        var (settings, state) = Load();
        var pc = Path.Combine(Target, "prace", Sklep);
        var nas = Path.Combine(Target, "nas", Sklep);
        var onPc = Path.Combine(pc, "Pracovní");
        var onNas = Path.Combine(nas, "Pracovní");
        var pcBefore = Ws.DetailedSnapshot(Path.Combine(Target, "prace"), Path.Combine(Target, "server"));
        string Before(string name) => Hash(Path.Combine(onNas, name));
        var (stock, issue, orders, prices) = (Before("Stav sklepu nářadí.ods"), Before("Měsíční přehled 2026-11.ods"), Before("Nabídky materiálu.ods"), Before("Ceník květin.ods"));
        var untouched = new[]
        {
            Path.Combine(onNas, "Seznam nářadí.ods"),
            Path.Combine(onNas, "Evidence klíčů.xlsx"),
            Path.Combine(onNas, "Instrukce 2026.ods"),
            Path.Combine(nas, "Originals", "Román A4.jpg"),
            Path.Combine(nas, "Originals", "Román E3.jpg"),
            Path.Combine(nas, "Originals", "Román Z1.jpg"),
        };
        var untouchedBefore = untouched.Select(path => (Hash(path), File.GetLastWriteTimeUtc(path))).ToList();

        var (result, log) = await SyncAsync(settings, state);

        Assert.Equal(NasSyncOutcome.Finished, result.Outcome);
        Assert.Equal(pcBefore, Ws.DetailedSnapshot(Path.Combine(Target, "prace"), Path.Combine(Target, "server")));
        Assert.Equal(untouchedBefore, untouched.Select(path => (Hash(path), File.GetLastWriteTimeUtc(path))));

        // Overwritten or new in Working: the same as on the PC. Current did not exist on the NAS at all.
        foreach (var name in new[] { "Stav sklepu nářadí.ods", "Měsíční přehled 2026-11.ods", "Nabídky materiálu.ods", "Ceník květin.ods", "Štítek románu.lbx", "Ceník dodavatele.xlsx" })
            Assert.Equal(Hash(Path.Combine(onPc, name)), Before(name));
        Assert.Equal(Contents(Path.Combine(pc, "Aktuální")).Count - 1, Contents(Path.Combine(nas, "Aktuální")).Count); // without the unmanaged Souhrn přehledu 2026-10.ods

        // What something else had changed is in Backup, once; the version of the last synchronization is not.
        Assert.Equal(issue, Hash(Assert.Single(Backups(nas, "Měsíční přehled 2026-11"), path => Hash(path) == issue)));
        Assert.Single(Backups(nas, "Nabídky materiálu"), path => Hash(path) == orders);
        Assert.Equal(prices, Hash(Assert.Single(Backups(nas, "Ceník květin"))));
        Assert.Empty(Backups(nas, "Stav sklepu nářadí"));
        Assert.DoesNotContain(stock, Contents(Path.Combine(nas, "Záloha")));
        Assert.Empty(Backups(nas, "Štítek románu"));

        // The missing backups from the PC, last year straight into Archive.
        var lastYear = (DateTime.Now.Year - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Single(Backups(nas, "Instrukce 2026"));
        Assert.True(File.Exists(Path.Combine(nas, "Archiv", lastYear, $"Seznam nářadí {lastYear}-12-15-10-20.ods")));
        Assert.True(File.Exists(Path.Combine(nas, "Archiv", lastYear, $"{lastYear}-10-15", "Seznam nářadí.ods")));

        // The managed folders.
        Assert.Equal(3, Directory.GetFiles(Path.Combine(nas, "Labels")).Length);
        Assert.Equal(Hash(Path.Combine(pc, "Originals", "Román A3.jpg")), Hash(Path.Combine(nas, "Originals", "Román A3.jpg")));
        Assert.True(File.Exists(Path.Combine(nas, "Originals", "Román B2.jpg")));
        Assert.False(File.Exists(Path.Combine(nas, "Originals", "Thumbs.db")));
        Assert.True(File.Exists(Path.Combine(nas, "Nabídky", "Rýmy", "Nová", "Nabídka R-12.pdf")));
        Assert.True(File.Exists(Path.Combine(Target, "nas", "Dílna", "Pracovní", "Nářadí.ods")));
        Assert.True(File.Exists(Path.Combine(Target, "nas", "Dílna", "Fotky", "Pila.jpg")));
        Assert.False(Directory.Exists(Path.Combine(Target, "nas", "chybí")));
        Assert.False(Directory.Exists(Path.Combine(Target, "nas", "Kancelář")));

        // Exactly the four of the script are missing, and the log names them.
        Assert.Equal(4, state.Nas.NotCopied);
        foreach (var name in new[] { "Evidence klíčů.xlsx", "Román A4.jpg", "Román E3.jpg", "Revize" })
            Assert.Contains(log, line => line.Contains(name, StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("Román Z1.jpg", StringComparison.Ordinal));

        var after = Ws.DetailedSnapshot(Path.Combine(Target, "nas"));
        var (second, secondLog) = await SyncAsync(settings, state);
        Assert.Equal(0, second.Summary.Done);
        Assert.Equal(4, state.Nas.NotCopied);
        Assert.Equal(after, Ws.DetailedSnapshot(Path.Combine(Target, "nas")));
        Assert.DoesNotContain(secondLog, line => line.Contains("Měsíční přehled", StringComparison.Ordinal));
    }

    [Fact]
    public void Script_WithAFolderOnNas_WritesTheCopiesOnlyThere()
    {
        Directory.CreateDirectory(Ws.Nas);
        TempWorkspace.WriteFile(Path.Combine(Ws.Nas, "UKÁZKA 1", "Pracovní", "Skutečný.ods"), "práce z notebooku");
        var real = Ws.DetailedSnapshot(Path.Combine(Ws.Nas, "UKÁZKA 1"));

        var (exitCode, output) = RunScript("-Slozka", Target, "-SlozkaNas", OnNas);

        Assert.True(exitCode == 0, output);
        var (settings, state) = Load();
        Assert.Equal(
            new[] { Path.Combine(OnNas, Sklep), "", Path.Combine(OnNas, "Dílna"), Path.Combine(OnNas, "chybí", "Revize") },
            settings.Groups.Select(group => group.NasRoot));
        Assert.All(state.Nas.Files.Values, file => Assert.StartsWith(OnNas, file.Working!.Path, StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith(OnNas, Assert.Single(state.Nas.Folders.Values).Path, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(OnNas, Sklep, "Pracovní", "Instrukce 2026.ods")));
        Assert.False(Directory.Exists(Path.Combine(Target, "nas")));
        Assert.Equal(real, Ws.DetailedSnapshot(Path.Combine(Ws.Nas, "UKÁZKA 1")));
        Assert.Equal(new[] { "M4-zkouska", "UKÁZKA 1" }, Directory.GetFileSystemEntries(Ws.Nas).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Anything but a new or empty folder of its own is refused before anything is written, also into -Slozka. The reason
    /// is a part of the message without accents, because the output of the script has the code page of the console.
    /// </summary>
    [Theory]
    [InlineData("not empty", "Skript zapisuje jen do nov")]
    [InlineData("a file", "je soubor, ne slo")]
    [InlineData("root of a disk", "en disku nebo sd")]
    [InlineData("root of a shared folder", "en disku nebo sd")]
    [InlineData("not a full path", "cestu ke slo")]
    [InlineData("missing folder above", "neexistuje nebo NAS neodpov")]
    [InlineData("in the test folder", "mimo sebe")]
    [InlineData("above the test folder", "mimo sebe")]
    [InlineData("real data", "data StorageFerry")]
    [InlineData("temporary mode", "-SlozkaNas s -PrechodnyRezim")]
    public void Script_RefusesTheFolderOnNas(string why, string reason)
    {
        Directory.CreateDirectory(Ws.Nas);
        var folder = why switch
        {
            "root of a disk" => Path.GetPathRoot(Ws.Root)!,
            "root of a shared folder" => @"\\192.0.2.2\prace",
            "not a full path" => @"NAS\M4-zkouska",
            "missing folder above" => Path.Combine(Ws.Nas, "překlep", "M4-zkouska"),
            "in the test folder" => Path.Combine(Target, "nas"),
            "above the test folder" => Ws.Root,
            "real data" => Path.Combine(AppData, "StorageFerry", "nas"),
            _ => OnNas,
        };
        if (why == "not empty")
            TempWorkspace.WriteFile(Path.Combine(OnNas, "důležité.ods"), "nesmí zmizet");
        else if (why == "a file")
            TempWorkspace.WriteFile(OnNas, "nesmí zmizet");
        var before = Ws.Snapshot();

        var (exitCode, output) = RunScript(why == "temporary mode" ? ["-Slozka", Target, "-SlozkaNas", folder, "-PrechodnyRezim"] : ["-Slozka", Target, "-SlozkaNas", folder]);

        Assert.True(exitCode != 0, output);
        Assert.Contains(reason, OneLine(output), StringComparison.Ordinal);
        Assert.Equal(before, Ws.Snapshot());
    }

    /// <summary>The error output of PowerShell without its line breaks, which fall anywhere by the width of the console.</summary>
    private static string OneLine(string output) =>
        string.Concat(output.Split(["\r\n", "\n"], StringSplitOptions.None).Select(line => line.StartsWith("  ", StringComparison.Ordinal) ? line.TrimStart() : line));

    /// <summary>
    /// Steps 16–18 of the trial: the download in the temporary mode, then the mode off with the old working folders as the
    /// mirror on the NAS, a synchronization that has nothing to copy yet, and the download with the synchronization after
    /// it. Whatever was on the NAS is there after it too (docs/rozbor_m4.md, 7).
    /// </summary>
    [Fact]
    public async Task Script_TheEndOfTheTemporaryMode_LosesNothingOnNas()
    {
        var (exitCode, output) = RunScript("-Slozka", Target, "-PrechodnyRezim");
        Assert.True(exitCode == 0, output);
        Assert.False(Directory.Exists(Path.Combine(Target, "nas")));
        var work = Path.Combine(Target, "prace");
        var dialogs = new FakeDialogs();
        using var vm = new MainViewModel(new AppVersion("0.4.0", null), AppLanguage.Czech, new AppDataStore(Path.Combine(Target, "data")), new AppLog(null), dialogs, new FakeShell(), new ImmediateDispatcher(), new FakeDriveLookup(), OperationService());
        await vm.InitializeAsync();

        // 16. In the temporary mode: no button and not a word about the NAS as a mirror.
        await vm.DownloadCommand.ExecuteAsync();
        Assert.False(vm.ShowsSyncButton);
        Assert.Null(new AppDataStore(Path.Combine(Target, "data")).LoadState(out _).Nas.LastSyncUtc);

        // 17. The mode off; the working folders move to the PC and the old ones become the mirror.
        dialogs.OnEditSettings = (current, _) =>
        {
            var edited = current.Clone();
            edited.WorkingFoldersOnNas = false;
            edited.Groups.RemoveAll(group => group.Name == "Sklep NAS");
            foreach (var group in edited.Groups)
                (group.PcRoot, group.NasRoot) = (Path.Combine(Target, "pc", group.Name), group.PcRoot);
            return edited;
        };
        await vm.OpenSettingsCommand.ExecuteAsync();
        Assert.Empty(dialogs.Errors);
        var before = Ws.DetailedSnapshot(work);
        var contents = Contents(work);
        var stock = Hash(Path.Combine(work, Sklep, "Pracovní", "Stav sklepu nářadí.ods"));
        await vm.SyncNasCommand.ExecuteAsync();
        Assert.Equal(before, Ws.DetailedSnapshot(work));

        // 18. The download to the PC, after it the synchronization.
        await vm.DownloadCommand.ExecuteAsync();

        Assert.Empty(contents.Except(Contents(work)));
        Assert.Single(Backups(Path.Combine(work, Sklep), "Stav sklepu nářadí"), path => Hash(path) == stock);
        Assert.Equal(
            Hash(Path.Combine(Target, "pc", Sklep, "Pracovní", "Stav sklepu nářadí.ods")),
            Hash(Path.Combine(work, Sklep, "Pracovní", "Stav sklepu nářadí.ods")));
        var log = vm.LogEntries.Select(entry => entry.Message).ToList();
        Assert.Contains(log, line => line.Contains("Ceník dodavatele", StringComparison.Ordinal) && line.Contains("~$Ceník dodavatele.xlsx", StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("Román B2.jpg", StringComparison.Ordinal));
    }
}
