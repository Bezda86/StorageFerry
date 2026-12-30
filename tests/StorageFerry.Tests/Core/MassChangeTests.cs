// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.RegularExpressions;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The guard against a mass change of a managed folder (CLAUDE.md, rule 12; docs/rozbor_m4c.md, 3 and 7) in the check, the
/// download and the upload: the limits and what counts, the changed files not checked, and the code that writes, which
/// overwrites so many files only after the user confirmed it. All in a TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class MassChangeTests : IDisposable
{
    private readonly FolderFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private static string NotConfirmed(int files) => TextFormat.Format(Strings.Log_MassChangeNotConfirmed, "Originals", files);

    private IEnumerable<string> Warnings => _fx.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message);

    // ------------------------------------------------------------------ The limits (docs/rozbor_m4c.md, 3.1)

    /// <summary>The approved row of the table: from how many overwritten files the guard steps in, by the size of the folder.</summary>
    [Theory]
    [InlineData(5, 5)]
    [InlineData(8, 5)]
    [InlineData(9, 5)]
    [InlineData(10, 6)]
    [InlineData(15, 8)]
    [InlineData(30, 16)]
    [InlineData(39, 20)]
    [InlineData(60, 20)]
    [InlineData(120, 20)]
    [InlineData(300, 20)]
    [InlineData(1000, 20)]
    public void TheLimit_DependsOnTheSizeOfTheFolder(int known, int limit)
    {
        Assert.Null(MassChange.Of(limit - 1, known));
        Assert.Equal(new MassChange(limit, known), MassChange.Of(limit, known));
    }

    [Fact]
    public void FewerThanFive_AreNeverAMassChange()
    {
        Assert.Null(MassChange.Of(4, 4));
        Assert.Null(MassChange.Of(0, 0));
    }

    // ------------------------------------------------------------------ The check (3.2)

    /// <summary>Changed and known are only the files the application knows on both sides; a file somebody has open is changed too.</summary>
    [Fact]
    public async Task Check_CountsEachSideAlone_AndOnlyTheKnownFiles()
    {
        var photos = _fx.SyncedPhotos(12);
        _fx.OverwrittenOnServer(photos.Take(7));
        _fx.OverwrittenOnPc(photos.Skip(7));
        TempWorkspace.CreateLibreOfficeLock(_fx.ServerFile(photos[0]), "Jana Nováková", "KANC-02");
        _fx.OnServer("nová na serveru.jpg", "nová");
        _fx.OnPc("nová na PC.jpg", "nová");

        var result = await _fx.CheckAsync();

        Assert.Equal((12, new MassChange(7, 12), null), (result.Known, result.MassChangeOnServer, result.MassChangeOnPc));

        // One less is a normal change: 6 of 12 are not more than a half.
        _fx.OnServer(photos[6], photos[6]);
        Assert.Null((await _fx.CheckAsync()).MassChangeOnServer);
    }

    [Fact]
    public async Task Check_LeavesOutConflicts_DeletedFiles_AndWhatIsNotTransferred()
    {
        var photos = _fx.SyncedPhotos(9);
        _fx.OverwrittenOnServer(photos);
        _fx.OverwrittenOnPc(photos.Take(2));
        File.Delete(_fx.PcFile(photos[2]));
        File.Delete(_fx.ServerFile(photos[3]));
        foreach (var script in new[] { "a.cmd", "b.cmd", "c.cmd" })
        {
            _fx.Synced(script, "původní");
            _fx.OnServer(script, "jiný", FolderFixture.Earlier.AddHours(1));
        }

        var result = await _fx.CheckAsync();

        // Two conflicts and a file deleted on each side: nothing overwrites them, and the deleted ones are not on both sides.
        Assert.Equal((7, new MassChange(5, 7)), (result.Known, result.MassChangeOnServer));
    }

    [Fact]
    public async Task CheckOnThePcOnly_KnowsTheChangesThere()
    {
        var photos = _fx.SyncedPhotos(10);
        _fx.OverwrittenOnServer(photos);
        _fx.OverwrittenOnPc(photos.Take(5));
        File.Delete(_fx.PcFile(photos[9]));
        _fx.OnPc("nová.jpg", "nová");

        var result = await _fx.CheckLocalAsync();

        Assert.Equal((9, null, new MassChange(5, 9)), (result.Known, result.MassChangeOnServer, result.MassChangeOnPc));
    }

    // ------------------------------------------------------------------ The preparation: what is checked in the window

    [Fact]
    public async Task Download_TheChangedFilesAreNotChecked_TheNewOnesAre()
    {
        var photos = _fx.SyncedPhotos(12);
        _fx.OverwrittenOnServer(photos.Take(7));
        _fx.OnServer("nová.jpg", "nová");

        var plan = await _fx.PlanDownloadAsync();

        Assert.Equal(new MassChange(7, 12), plan.MassChange);
        Assert.Equal(["nová.jpg"], plan.Files.Where(file => file.SelectedByDefault).Select(file => file.RelativePath));
        Assert.Equal(7, plan.Count(FolderDownloadAction.Changed));

        _fx.OnServer(photos[6], photos[6]);
        plan = await _fx.PlanDownloadAsync();
        Assert.Null(plan.MassChange);
        Assert.All(plan.Files, file => Assert.True(file.SelectedByDefault));
    }

    [Fact]
    public async Task Upload_TheChangedFilesAreNotChecked_TheNewOnesAre()
    {
        var photos = _fx.SyncedPhotos(12);
        _fx.OverwrittenOnPc(photos.Take(7));
        _fx.OnPc("nová.jpg", "nová");

        var plan = Assert.IsType<FolderUploadItem>(await _fx.PlanUploadAsync());

        Assert.Equal(new MassChange(7, 12), plan.MassChange);
        Assert.Equal(["nová.jpg"], plan.Files.Where(file => file.SelectedByDefault).Select(file => file.RelativePath));
        Assert.Equal(7, plan.Count(FolderUploadAction.Changed));

        _fx.OnPc(photos[6], photos[6]);
        plan = Assert.IsType<FolderUploadItem>(await _fx.PlanUploadAsync());
        Assert.Null(plan.MassChange);
        Assert.All(plan.Files, file => Assert.True(file.SelectedByDefault));
    }

    // ------------------------------------------------------------------ The code that writes

    /// <summary>Whatever chose the files: without the confirmation only the changed ones are left out, the rest is copied.</summary>
    [Fact]
    public async Task Download_WithoutTheConfirmation_OverwritesNothing()
    {
        var photos = _fx.SyncedPhotos(20);
        _fx.OverwrittenOnServer(photos);
        _fx.OnServer("nová.jpg", "nová");
        var service = _fx.OperationService();
        var plan = await _fx.PlanDownloadAsync(service);
        var numbers = new List<int>();

        var summary = await _fx.ExecuteDownloadAsync(service, [plan], _ => true, progress: new DirectProgress<OperationProgress>(progress => numbers.Add(progress.Number)));

        Assert.Equal((1, 20, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.All(photos, photo => Assert.Equal(photo, File.ReadAllText(_fx.PcFile(photo))));
        Assert.Equal("nová", File.ReadAllText(_fx.PcFile("nová.jpg")));
        Assert.Equal([NotConfirmed(20)], Warnings);
        Assert.Equal(21, Assert.Single(numbers));
    }

    [Fact]
    public async Task Download_Confirmed_OverwritesThemAll_AndNothingIsLeftToAskAbout()
    {
        var photos = _fx.SyncedPhotos(20);
        _fx.OverwrittenOnServer(photos);

        var summary = await _fx.DownloadAsync(choose: _ => true, confirmed: true);

        Assert.Equal((20, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.All(photos, photo => Assert.Equal("zašifrováno na serveru " + photo, File.ReadAllText(_fx.PcFile(photo))));
        Assert.Empty(Warnings);
        Assert.Null((await _fx.CheckAsync()).MassChangeOnServer);
    }

    /// <summary>The number of the files chosen in one download decides, not how many changed: a few of them need no answer.</summary>
    [Fact]
    public async Task Download_OfAFewOfThem_NeedsNoConfirmation()
    {
        var photos = _fx.SyncedPhotos(40);
        _fx.OverwrittenOnServer(photos);
        var few = photos.Take(19).ToHashSet();

        var summary = await _fx.DownloadAsync(choose: file => few.Contains(file.RelativePath));

        Assert.Equal((19, 0), (summary.Done, summary.Skipped));
        Assert.Equal("zašifrováno na serveru " + photos[18], File.ReadAllText(_fx.PcFile(photos[18])));
        Assert.Equal(photos[19], File.ReadAllText(_fx.PcFile(photos[19])));
        Assert.Empty(Warnings);
    }

    [Fact]
    public async Task Upload_WithoutTheConfirmation_OverwritesNothing()
    {
        var photos = _fx.SyncedPhotos(8);
        _fx.OverwrittenOnPc(photos.Take(5));
        _fx.OnPc("nová.jpg", "nová");
        var service = _fx.OperationService();
        var plan = await _fx.PrepareUploadAsync(service);
        var numbers = new List<int>();

        var summary = await _fx.ExecuteUploadAsync(service, plan.Folders, plan.PreparedAtUtc, _ => true, new DirectProgress<OperationProgress>(progress => numbers.Add(progress.Number)));

        Assert.Equal((1, 5, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.All(photos, photo => Assert.Equal(photo, File.ReadAllText(_fx.ServerFile(photo))));
        Assert.Equal("nová", File.ReadAllText(_fx.ServerFile("nová.jpg")));
        Assert.Equal([NotConfirmed(5)], Warnings);
        Assert.Equal(6, Assert.Single(numbers));
    }

    [Fact]
    public async Task Upload_Confirmed_OverwritesThemAll_AndAFewNeedNoConfirmation()
    {
        var photos = _fx.SyncedPhotos(8);
        _fx.OverwrittenOnPc(photos);

        var few = await _fx.UploadAsync(choose: file => string.CompareOrdinal(file.RelativePath, photos[4]) < 0);
        Assert.Equal((4, 0), (few.Done, few.Skipped));

        _fx.OverwrittenOnPc(photos.Take(4).Select(photo => photo));
        foreach (var photo in photos.Take(4))
            _fx.OnPc(photo, "ještě jednou " + photo, FolderFixture.Earlier.AddHours(2));
        var summary = await _fx.UploadAsync(choose: _ => true, confirmed: true);

        Assert.Equal((8, 0, 0), (summary.Done, summary.Skipped, summary.Failed));
        Assert.Equal("ještě jednou " + photos[0], File.ReadAllText(_fx.ServerFile(photos[0])));
        Assert.Equal("zašifrováno na PC " + photos[7], File.ReadAllText(_fx.ServerFile(photos[7])));
        Assert.Empty(Warnings);
    }

    /// <summary>
    /// Only the answer of the user confirms a mass change: the application sets it in two places, each right after the
    /// question, whose default answer is No.
    /// </summary>
    [Fact]
    public void OnlyTheAnswerOfTheUserConfirmsIt()
    {
        var setting = Repository.CSharpSources()
            .SelectMany(file => Regex.Matches(file.Source, ".*MassChangeConfirmed = true.*").Select(line => (file.Relative, Line: line.Value.Trim())))
            .ToList();

        Assert.Equal(2, setting.Count);
        Assert.All(setting, found =>
        {
            Assert.Equal("StorageFerry.ViewModels/MainViewModel.cs", found.Relative);
            Assert.StartsWith("return ConfirmMassChange(Strings.", found.Line, StringComparison.Ordinal);
            Assert.EndsWith("? choice with { MassChangeConfirmed = true } : choice.WithoutChanged();", found.Line, StringComparison.Ordinal);
        });
        var dialogs = Repository.CSharpSources().Single(file => file.Relative == "StorageFerry.App/Services/WpfServices.cs").Source;
        Assert.Matches(@"public bool Confirm\(string title, string message\) =>\s+Show\([^;]*MessageBoxButton\.YesNo, MessageBoxImage\.Question, MessageBoxResult\.No\) == MessageBoxResult\.Yes;", dialogs);
    }
}
