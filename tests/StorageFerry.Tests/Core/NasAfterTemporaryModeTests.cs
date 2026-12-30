// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The first synchronization after the end of the temporary mode (docs/rozbor_m4.md, 7): the folders on the NAS were the
/// working folders, so work that is nowhere else may lie there. Whatever content was on the NAS before it is there after it.
/// </summary>
public sealed class NasAfterTemporaryModeTests : IDisposable
{
    private const string Stav = "Stav sklepu.ods";
    private const string Vydej = "Měsíční přehled 2026-11.ods";
    private const string Instrukce = "Instrukce 2026.ods";
    private const string Cenik = "Ceník květin.ods";

    /// <summary>The last save on the notebook; the versions from the server are older.</summary>
    private static readonly DateTime OnNotebook = NasFixture.Later.AddHours(3);

    private readonly NasFixture _fx = new(Stav, Vydej, Instrukce, Cenik);

    public NasAfterTemporaryModeTests()
    {
        _fx.AddFolder();

        // Not uploaded to the company; the older versions from the server with and without their backup; the same; open.
        _fx.OnNas(@"Working\" + Stav, "stav 1.8, nenahraný", OnNotebook);
        _fx.OnNas(@"Current\" + Stav, "stav 1.7");
        _fx.OnNas(@"Working\" + Vydej, "přehled, starší verze");
        _fx.OnNas(@"Current\" + Vydej, "přehled, starší verze");
        _fx.OnNas(Path.Combine("Backup", BackupName.For(Vydej, NasFixture.Earlier)), "přehled, starší verze");
        _fx.OnNas(@"Working\" + Instrukce, "instrukce");
        _fx.OnNas(@"Current\" + Instrukce, "instrukce");
        _fx.OnNas(@"Working\" + Cenik, "ceník, otevřený na notebooku", OnNotebook);
        TempWorkspace.CreateLibreOfficeLock(_fx.Nas("Working", Cenik), "Karel", "NOTEBOOK");

        // What the application does not manage, and what the temporary mode saved before.
        _fx.OnNas(@"Working\Poznámky.txt", "jiný soubor");
        _fx.OnNas(@"Backup\Stav sklepu 2026-12-01-10-00.ods", "stav 1.6");
        _fx.OnNas(@"Archive\2025\Stav sklepu 2025-11-03-08-15.ods", "stav 1.2");

        _fx.OnNas(@"Originals\Román A1.jpg", "A1");
        _fx.OnNas(@"Originals\Román A2.jpg", "A2, upravený a nenahraný", OnNotebook);
        _fx.OnNas(@"Originals\Román Z1.jpg", "Z1, nový a nenahraný", OnNotebook);
        _fx.OnNas(@"Originals\Sklep 2027\Román Z2.jpg", "Z2, nový a nenahraný", OnNotebook);
    }

    public void Dispose() => _fx.Dispose();

    private static string Format(string text, params object?[] arguments) => TextFormat.Format(text, arguments);

    private static string Local(DateTime utc) => utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private static string NameOf(string file) => Path.GetFileNameWithoutExtension(file);

    /// <summary>What the first download from the company leaves on the PC.</summary>
    private void DownloadToPc()
    {
        foreach (var folder in new[] { "Working", "Current" })
        {
            _fx.OnPc(Path.Combine(folder, Stav), "stav 1.7");
            _fx.OnPc(Path.Combine(folder, Vydej), "přehled, nová verze", NasFixture.Later);
            _fx.OnPc(Path.Combine(folder, Instrukce), "instrukce");
            _fx.OnPc(Path.Combine(folder, Cenik), "ceník z firmy", NasFixture.Later);
        }
        _fx.OnPc(@"Originals\Román A1.jpg", "A1");
        _fx.OnPc(@"Originals\Román A2.jpg", "A2 z firmy");
        _fx.OnPc(@"Originals\Román A3.jpg", "A3 z firmy");
    }

    /// <summary>Before the first download there is nothing on the PC: nothing on the NAS is copied, moved or overwritten.</summary>
    [Fact]
    public async Task BeforeTheFirstDownload_NothingChanges()
    {
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Nas, _fx.Ws.Pc);

        foreach (var trigger in Enum.GetValues<NasSyncTrigger>())
            await _fx.SyncAsync(trigger);

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Nas, _fx.Ws.Pc));
        Assert.Empty(_fx.State.Nas.Files);
        var missing = string.Join(", ", new[] { Stav, Vydej, Instrukce }.Select(file => NameOf(file) + " (Working, Current)")) + ", " + NameOf(Cenik) + " (Working), Originals";
        Assert.Equal("Info: " + Format(Strings.Log_NasMissingOnPc, missing), _fx.TakeLog()[0]);
    }

    /// <summary>The synchronization right after the first download: every content that was on the NAS is still there.</summary>
    [Fact]
    public async Task AfterTheFirstDownload_NoWorkFromTheNasIsLost()
    {
        var before = _fx.FilesOnNas();
        DownloadToPc();

        var result = await _fx.SyncAsync(NasSyncTrigger.AfterOperation);

        var after = _fx.FilesOnNas();
        Assert.All(before.Values, content => Assert.Contains(content, after.Values));

        // What nobody uploaded to the company is in Backup under the time of its save; the backup that was there is not doubled.
        Assert.Equal(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                [@"Archive\2025\Stav sklepu 2025-11-03-08-15.ods"] = "stav 1.2",
                [Path.Combine("Backup", BackupName.For(Stav, OnNotebook))] = "stav 1.8, nenahraný",
                [Path.Combine("Backup", BackupName.For(Vydej, NasFixture.Earlier))] = "přehled, starší verze",
                [@"Backup\Stav sklepu 2026-12-01-10-00.ods"] = "stav 1.6",
                [@"Current\" + Cenik] = "ceník z firmy",
                [@"Current\" + Instrukce] = "instrukce",
                [@"Current\" + Stav] = "stav 1.7",
                [@"Current\" + Vydej] = "přehled, nová verze",
                [@"Originals\Román A1.jpg"] = "A1",
                [@"Originals\Román A2.jpg"] = "A2, upravený a nenahraný",
                [@"Originals\Román A3.jpg"] = "A3 z firmy",
                [@"Originals\Román Z1.jpg"] = "Z1, nový a nenahraný",
                [@"Originals\Sklep 2027\Román Z2.jpg"] = "Z2, nový a nenahraný",
                [@"Working\.~lock.Ceník květin.ods#"] = after[@"Working\.~lock.Ceník květin.ods#"],
                [@"Working\" + Cenik] = "ceník, otevřený na notebooku",
                [@"Working\" + Instrukce] = "instrukce",
                [@"Working\Poznámky.txt"] = "jiný soubor",
                [@"Working\" + Stav] = "stav 1.7",
                [@"Working\" + Vydej] = "přehled, nová verze",
            },
            after);

        var backup = _fx.Nas("Backup", BackupName.For(Vydej, NasFixture.Earlier));
        Assert.Equal(
            new[]
            {
                "Warning: " + Format(Strings.Log_NasCopyKept_Unknown, NameOf(Stav), "Working", Local(OnNotebook), _fx.Nas("Backup", BackupName.For(Stav, OnNotebook))),
                "Success: " + Format(Strings.Log_NasCopied, NameOf(Stav), "Working", _fx.Group.NasRoot),
                "Info: " + Format(Strings.Log_BackupAlreadyThere, NameOf(Vydej), backup),
                "Info: " + Format(Strings.Log_BackupAlreadyThere, NameOf(Vydej), backup),
                "Success: " + Format(Strings.Log_NasCopied, NameOf(Vydej), "Working, Current", _fx.Group.NasRoot),
                "Success: " + Format(Strings.Log_NasCopied, NameOf(Cenik), "Current", _fx.Group.NasRoot),
                "Warning: " + Format(Strings.Log_NasNotCopied, NameOf(Cenik), "Working", Format(Strings.Reason_NasCopyLocked, ".~lock.Ceník květin.ods#")),
                "Success: " + Format(Strings.Log_NasCopied, "Originals", Format(Strings.Log_Part_New, 1), _fx.Nas("Originals")),
                "Warning: " + Format(Strings.Log_NasNotCopied, "Originals", "Román A2.jpg", Format(Strings.Reason_NasCopyChangedElsewhere, Local(OnNotebook))),
                "Warning: " + Format(Strings.Log_NasOnlyOnNas, "Originals", 2, @"Román Z1.jpg, Sklep 2027\Román Z2.jpg"),
                "Warning: " + Format(Strings.Log_NasSyncDone, result.Summary.Text),
            },
            _fx.TakeLog());
        Assert.Equal((4, 2, 0), (result.Summary.Done, result.Summary.Skipped, result.Summary.Failed));
        Assert.Equal(2, _fx.State.Nas.NotCopied);
    }

    /// <summary>The next ones change nothing; the document that was open on the notebook goes to Backup once it is closed.</summary>
    [Fact]
    public async Task TheNextSynchronizations_LoseNothingEither()
    {
        var before = _fx.FilesOnNas();
        DownloadToPc();
        await _fx.SyncAsync(NasSyncTrigger.AfterOperation);
        _fx.RestartWithState();
        var afterFirst = _fx.Ws.DetailedSnapshot(_fx.Ws.Nas);

        await _fx.SyncAsync();
        Assert.Equal(afterFirst, _fx.Ws.DetailedSnapshot(_fx.Ws.Nas));

        File.Delete(_fx.Nas("Working", ".~lock.Ceník květin.ods#"));
        before.Remove(@"Working\.~lock.Ceník květin.ods#");
        await _fx.SyncAsync();

        var after = _fx.FilesOnNas();
        Assert.All(before.Values, content => Assert.Contains(content, after.Values));
        Assert.Equal("ceník, otevřený na notebooku", after[Path.Combine("Backup", BackupName.For(Cenik, OnNotebook))]);
        Assert.Equal("ceník z firmy", after[@"Working\" + Cenik]);
    }
}
