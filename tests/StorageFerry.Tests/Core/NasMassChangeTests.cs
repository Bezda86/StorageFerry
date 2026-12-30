// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The guard against a mass change in the synchronization to the NAS (CLAUDE.md, rule 12; docs/rozbor_m4c.md, 3): what
/// counts, the folder left out as a whole, the question of Sync now, and that nothing slips past it. All in a
/// TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class NasMassChangeTests : IDisposable
{
    private readonly NasFixture _fx = new("Seznam.ods");
    private readonly ManagedFolder _pictures;

    public NasMassChangeTests() => _pictures = _fx.AddFolder();

    public void Dispose() => _fx.Dispose();

    private async Task<NasFolderPlan> CompareAsync() => Assert.Single(await _fx.CompareAsync() is { } plan ? plan.Groups[0].Folders : []);

    private static string LeftOut(string folder, int changed, int known) =>
        $"{LogLevel.Warning}: {TextFormat.Format(Strings.Log_NasMassChange, folder, changed, known)}";

    private string OnNas(string name, string folder = "Originals") => File.ReadAllText(_fx.Nas(folder, name));

    // ------------------------------------------------------------------ What counts (3.2)

    [Fact]
    public async Task Compare_CountsTheCopiesThatWouldBeOverwritten_AndOnlyTheKnownFiles()
    {
        var photos = _fx.SyncedPhotos(_pictures, 30);
        _fx.OverwrittenOnPc(_pictures, photos.Take(18));
        for (var number = 1; number <= 5; number++)
            _fx.OnPc($@"Originals\nová {number}.jpg", "nová");
        foreach (var script in new[] { "a.cmd", "b.cmd", "c.cmd" })
        {
            _fx.SyncedInFolder(_pictures, script, script);
            _fx.OnPc($@"Originals\{script}", "jiný " + script, NasFixture.Later);
        }

        // Not overwritten: changed on the NAS by something else, open there, deleted there (it is copied as a new file).
        _fx.OnNas($@"Originals\{photos[0]}", "změněno na NAS z notebooku", NasFixture.Later);
        TempWorkspace.CreateLibreOfficeLock(_fx.Nas("Originals", photos[1]), "Já", "NOTEBOOK");
        File.Delete(_fx.Nas("Originals", photos[2]));

        var plan = await CompareAsync();

        Assert.Equal(new MassChange(15, 29), plan.MassChange);
        Assert.False(plan.HasWork);

        // One less is a normal change: 14 of 29 are not more than a half.
        _fx.OnPc($@"Originals\{photos[3]}", photos[3]);
        plan = await CompareAsync();
        Assert.Null(plan.MassChange);
        Assert.True(plan.HasWork);
    }

    /// <summary>What a download wrote or an upload confirmed does not count, also when it was saved again with the same content.</summary>
    [Fact]
    public async Task Compare_LeavesOutWhatMatchesItsBaseline()
    {
        var photos = _fx.SyncedPhotos(_pictures, 60);
        foreach (var photo in photos)
            _fx.Downloaded(_pictures, photo, "nová verze " + photo);

        var plan = await CompareAsync();
        Assert.Null(plan.MassChange);
        Assert.Equal(60, plan.Files.Count(file => file is { Overwrites: true, MatchesBaseline: true }));
        Assert.Empty(_fx.Hashed);

        // Changed after the download – and one of them only saved again: its content decides.
        foreach (var photo in photos.Take(20))
            _fx.OnPc($@"Originals\{photo}", "upraveno " + photo, NasFixture.Later.AddHours(1));
        Assert.Equal(new MassChange(20, 60), (await CompareAsync()).MassChange);

        _fx.OnPc($@"Originals\{photos[0]}", "nová verze " + photos[0], NasFixture.Later.AddHours(1));
        Assert.Null((await CompareAsync()).MassChange);
        Assert.Equal([_fx.Pc("Originals", photos[0])], _fx.Hashed);
    }

    /// <summary>A copy that differs only in its time is overwritten too; files the comparison finds the same are known without a record.</summary>
    [Fact]
    public async Task Compare_CountsCopiesWithAnotherTime_AndKnowsTheSameOnes()
    {
        for (var number = 1; number <= 5; number++)
        {
            _fx.OnPc($@"Originals\{number}.jpg", "stejná", NasFixture.Later);
            _fx.OnNas($@"Originals\{number}.jpg", "stejná");
        }
        Assert.Equal(new MassChange(5, 5), (await CompareAsync()).MassChange);

        for (var number = 6; number <= 10; number++)
            _fx.OnBoth($@"Originals\{number}.jpg", "převezme se");
        var plan = await CompareAsync();
        Assert.Null(plan.MassChange);
        Assert.Equal((5, 5), (plan.Files.Count(file => file.Decision == NasDecision.SameContent), plan.Files.Count(file => file.Decision == NasDecision.Adopt)));
    }

    /// <summary>The content of a copy on the PC that cannot be read may be anything, so it counts.</summary>
    [Fact]
    public async Task Compare_CountsACopyThatCannotBeRead()
    {
        var photos = _fx.SyncedPhotos(_pictures, 5);
        foreach (var photo in photos)
        {
            _fx.Downloaded(_pictures, photo, "nová verze " + photo);
            _fx.OnPc($@"Originals\{photo}", "nová verze " + photo, NasFixture.Later.AddHours(1));
        }
        Assert.Null((await CompareAsync()).MassChange);

        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.NasHash)
                throw new IOException("používá ho jiný program");
        };
        Assert.Equal(new MassChange(5, 5), (await CompareAsync()).MassChange);
    }

    // ------------------------------------------------------------------ The synchronization the user did not start

    [Theory]
    [InlineData(NasSyncTrigger.Automatic)]
    [InlineData(NasSyncTrigger.AfterOperation)]
    public async Task Sync_NotStartedByTheUser_LeavesTheWholeFolderOut_WithoutAQuestion(NasSyncTrigger trigger)
    {
        var photos = _fx.SyncedPhotos(_pictures, 8);
        _fx.OverwrittenOnPc(_pictures, photos.Take(5));
        _fx.OnPc(@"Originals\OBNOVA SOUBORŮ.txt", "zaplaťte");
        var icons = _fx.AddFolder("Labels");
        _fx.SyncedInFolder(icons, "Ikona.svg", "ikona");
        _fx.OnPc(@"Labels\Ikona.svg", "nová ikona", NasFixture.Later);
        _fx.OnPc(@"Working\Seznam.ods", "v2");
        var before = _fx.Ws.DetailedSnapshot(_fx.Nas("Originals"));

        var result = await _fx.SyncAsync(trigger, confirm: _ => throw new InvalidOperationException("Nobody may be asked."));

        // Not even the new file is copied; the other folder and the managed file are.
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Nas("Originals")));
        Assert.Equal(("nová ikona", "v2"), (OnNas("Ikona.svg", "Labels"), OnNas("Seznam.ods", "Working")));
        Assert.Equal((NasSyncOutcome.Finished, 2, 1, 0), (result.Outcome, result.Summary.Done, result.Summary.Skipped, result.Summary.Failed));
        Assert.Equal((1, true), (_fx.State.Nas.NotCopied, _fx.State.Nas.LastSyncUtc is not null));
        Assert.Contains(LeftOut("Originals", 5, 8), _fx.TakeLog());

        // Nothing has changed: the automatic one does not repeat it in the window. One more file, and it says it again.
        await _fx.SyncAsync(trigger);
        Assert.Equal(trigger == NasSyncTrigger.Automatic ? 0 : 1, _fx.TakeLog().Count(line => line == LeftOut("Originals", 5, 8)));
        _fx.OverwrittenOnPc(_pictures, photos.Skip(5).Take(1));
        await _fx.SyncAsync(trigger);
        Assert.Contains(LeftOut("Originals", 6, 8), _fx.TakeLog());
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Nas("Originals")));
    }

    [Fact]
    public async Task Sync_BelowTheLimit_CopiesAsBefore()
    {
        var photos = _fx.SyncedPhotos(_pictures, 8);
        _fx.OverwrittenOnPc(_pictures, photos.Take(4));

        var result = await _fx.SyncAsync(NasSyncTrigger.Automatic);

        Assert.Equal((4, 0), (result.Summary.Done, result.Summary.Skipped));
        Assert.Equal("zašifrováno " + photos[3], OnNas(photos[3]));
    }

    // ------------------------------------------------------------------ Sync now

    [Fact]
    public async Task SyncNow_AsksAboutEachFolderBeforeTheFirstWrite_AndNoLeavesOutOnlyThatOne()
    {
        var photos = _fx.SyncedPhotos(_pictures, 30);
        _fx.OverwrittenOnPc(_pictures, photos.Take(20));
        _fx.OnPc(@"Originals\nová.jpg", "nová");
        var drawings = _fx.AddFolder("Výkresy");
        _fx.OverwrittenOnPc(drawings, _fx.SyncedPhotos(drawings, 5));
        _fx.OnPc(@"Výkresy\nový.pdf", "nový");
        _fx.SyncedInFolder(_fx.AddFolder("Labels"), "Ikona.svg", "ikona");
        _fx.OnPc(@"Working\Seznam.ods", "v2");
        var before = _fx.Ws.DetailedSnapshot(_fx.Nas("Originals"));
        var asked = new List<NasMassChange>();

        var result = await _fx.SyncAsync(confirm: folder =>
        {
            // Everything is compared, nothing is written yet, and the last check of the roots is still to come.
            Assert.DoesNotContain(_fx.Points, point => point.Point is OperationPoint.NasRootCheck or OperationPoint.NasFolder);
            asked.Add(folder);
            return folder.FolderName == "Výkresy";
        });

        Assert.Equal(
            [new NasMassChange("Originals", new MassChange(20, 30), _fx.Nas("Originals")), new NasMassChange("Výkresy", new MassChange(5, 5), _fx.Nas("Výkresy"))],
            asked);
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Nas("Originals")));
        Assert.Equal(("zašifrováno foto 05.jpg", "nový", "v2"), (OnNas("foto 05.jpg", "Výkresy"), OnNas("nový.pdf", "Výkresy"), OnNas("Seznam.ods", "Working")));
        Assert.Equal((7, 1, 0), (result.Summary.Done, result.Summary.Skipped, result.Summary.Failed));
        Assert.Equal(1, _fx.State.Nas.NotCopied);
        Assert.Contains(LeftOut("Originals", 20, 30), _fx.TakeLog());

        // The next one asks only about the folder that is left.
        asked.Clear();
        result = await _fx.SyncAsync(confirm: folder =>
        {
            asked.Add(folder);
            return true;
        });
        Assert.Equal("Originals", Assert.Single(asked).FolderName);
        Assert.Equal((21, 0, 0), (result.Summary.Done, result.Summary.Skipped, _fx.State.Nas.NotCopied));
        Assert.Equal(("zašifrováno foto 20.jpg", "nová"), (OnNas("foto 20.jpg"), OnNas("nová.jpg")));
    }

    /// <summary>Whoever starts the synchronization without a way to ask gets the safe answer.</summary>
    [Fact]
    public async Task SyncNow_WithoutAQuestion_LeavesTheFolderOut()
    {
        _fx.OverwrittenOnPc(_pictures, _fx.SyncedPhotos(_pictures, 5));

        var result = await _fx.SyncAsync();

        Assert.Equal((0, 1), (result.Summary.Done, result.Summary.Skipped));
        Assert.Equal("foto 01.jpg", OnNas("foto 01.jpg"));

        // Nothing is left to write, so not even the roots are checked.
        Assert.DoesNotContain(_fx.Points, point => point.Point == OperationPoint.NasRootCheck);
    }

    [Fact]
    public async Task SyncNow_AnErrorOfTheQuestion_EndsItBeforeTheFirstWrite()
    {
        _fx.OverwrittenOnPc(_pictures, _fx.SyncedPhotos(_pictures, 5));
        _fx.OnPc(@"Working\Seznam.ods", "v2");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _fx.SyncAsync(confirm: _ => throw new InvalidOperationException("okno nejde otevřít")));

        Assert.Equal("foto 01.jpg", OnNas("foto 01.jpg"));
        Assert.False(File.Exists(_fx.Nas("Working", "Seznam.ods")));
    }

    // ------------------------------------------------------------------ Nothing slips past it

    /// <summary>
    /// Ransomware that starts while the synchronization copies three hundred downloaded files: they were not counted, so
    /// each of them is copied only as it was compared.
    /// </summary>
    [Fact]
    public async Task Sync_AFileThatDidNotCount_IsCopiedOnlyAsItWasCompared()
    {
        var photos = _fx.SyncedPhotos(_pictures, 20);
        foreach (var photo in photos)
            _fx.Downloaded(_pictures, photo, "nová verze " + photo);
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.NasFolder && path == _fx.Nas("Originals", photos[1]))
            {
                foreach (var photo in photos)
                    _fx.OnPc($@"Originals\{photo}", "zašifrováno " + photo, NasFixture.Later.AddHours(1));
            }
        };

        var result = await _fx.SyncAsync(NasSyncTrigger.AfterOperation);

        Assert.Equal((1, 19), (result.Summary.Done, result.Summary.Skipped));
        Assert.Equal("nová verze " + photos[0], OnNas(photos[0]));
        Assert.All(photos.Skip(1), photo => Assert.Equal(photo, OnNas(photo)));
        Assert.Contains($"{LogLevel.Warning}: {TextFormat.Format(Strings.Log_NasNotCopied, "Originals", photos[1], Strings.Reason_PcCopyChangedWhileReading)}", _fx.TakeLog());

        // Now they do not match their baselines any more.
        _fx.OnPoint = null;
        await _fx.SyncAsync(NasSyncTrigger.Automatic);
        Assert.Contains(LeftOut("Originals", 20, 20), _fx.TakeLog());
    }
}
