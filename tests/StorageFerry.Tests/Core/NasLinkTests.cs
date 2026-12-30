// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Links on the NAS (CLAUDE.md, rule 10; docs/rozbor_m4.md, 5.6): a folder under the root folder of the group that is a link
/// may lead anywhere, even to the company server. Nothing is written through it – not to the folders of the managed files,
/// not to a managed folder, not by the yearly move – and the log says so. The links in these tests are real junctions.
/// </summary>
public sealed class NasLinkTests : IDisposable
{
    private const string Stav = "Stav sklepu.ods";
    private const string OldBackup = "Stav sklepu 2025-03-01-08-00.ods";
    private const string LastYearsBackup = "Stav sklepu 2025-10-15-10-00.ods";
    private const string ThisYearsBackup = "Stav sklepu 2026-12-11-10-00.ods";
    private readonly NasFixture _fx = new(Stav);

    public void Dispose() => _fx.Dispose();

    /// <summary>Where the links lead: out of the root folder of the group on the NAS.</summary>
    private string Elsewhere => Path.Combine(_fx.Ws.Root, "elsewhere");

    private void Link(params string[] folderOnNas) => TempWorkspace.CreateJunction(_fx.Nas(folderOnNas), Elsewhere);

    private string Reason(params string[] folderOnNas) => TextFormat.Format(Strings.Reason_FolderIsLink, _fx.Nas(folderOnNas));

    private static string NotCopied(string name, string part, string reason, string level = "Warning") =>
        level + ": " + TextFormat.Format(Strings.Log_NasNotCopied, name, part, reason);

    private void AssertNothingElsewhere() => Assert.Empty(Directory.GetFileSystemEntries(Elsewhere, "*", SearchOption.AllDirectories));

    // ------------------------------------------------------------------ A link directly in the root folder

    /// <summary>The other folder is synced; the next synchronization does not write through the link either.</summary>
    [Theory]
    [InlineData("Current", "Working")]
    [InlineData("Working", "Current")]
    public async Task AFolderOfTheFiles_IsNotWrittenThrough(string linked, string other)
    {
        _fx.OnPc($@"{linked}\{Stav}", "v2");
        _fx.OnPc($@"{other}\{Stav}", "v2");
        Link(linked);

        for (var sync = 1; sync <= 2; sync++)
        {
            await _fx.SyncAsync();

            AssertNothingElsewhere();
            Assert.Equal("v2", File.ReadAllText(_fx.Nas(other, Stav)));
            Assert.Single(_fx.TakeLog(), NotCopied("UKÁZKA 1", linked, Reason(linked)));
            Assert.Equal(1, _fx.State.Nas.NotCopied);
        }
    }

    /// <summary>One line for the folder, whatever number of files it has.</summary>
    [Fact]
    public async Task AManagedFolder_IsNotWrittenThrough()
    {
        _fx.AddFolder();
        _fx.OnPc(@"Originals\Román A1.jpg", "A1");
        _fx.OnPc(@"Originals\Sklep\Román B1.jpg", "B1");
        Link("Originals");

        for (var sync = 1; sync <= 2; sync++)
        {
            await _fx.SyncAsync();

            AssertNothingElsewhere();
            Assert.Equal(NotCopied("UKÁZKA 1", "Originals", Reason("Originals")), _fx.TakeLog()[0]);
            Assert.Equal(1, _fx.State.Nas.NotCopied);
        }
    }

    /// <summary>Neither the missing backups nor the yearly move go through a link in place of Backup or Archive.</summary>
    [Theory]
    [InlineData("Backup")]
    [InlineData("Archive")]
    public async Task TheBackups_AreNotWrittenThrough(string linked)
    {
        _fx.OnPc($@"Working\{Stav}", "v2");
        _fx.OnPc($@"Backup\{ThisYearsBackup}", "v1");
        _fx.OnPc($@"Archive\2025\{LastYearsBackup}", "v0");
        Link(linked);
        _fx.OnNas($@"Backup\{OldBackup}", "stará");
        var before = _fx.Ws.DetailedSnapshot(Elsewhere);

        await _fx.SyncAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(Elsewhere));
        Assert.Equal("stará", File.ReadAllText(_fx.Nas("Backup", OldBackup)));
        Assert.Equal("v2", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Single(_fx.TakeLog(), NotCopied("UKÁZKA 1", linked, Reason(linked)));
        Assert.Equal(1, _fx.State.Nas.NotCopied);
    }

    /// <summary>The target of the link is gone: the link is still there and nothing is created where it leads.</summary>
    [Fact]
    public async Task ALinkThatLeadsNowhere_IsNotWrittenThrough()
    {
        _fx.OnPc($@"Working\{Stav}", "v2");
        Link("Working");
        Directory.Delete(Elsewhere);

        await _fx.SyncAsync();

        Assert.False(Directory.Exists(Elsewhere));
        Assert.Contains(NotCopied("UKÁZKA 1", "Working", Reason("Working")), _fx.TakeLog());
    }

    /// <summary>With nothing to copy there a link is nobody's problem.</summary>
    [Theory]
    [InlineData("Current")]
    [InlineData("Backup")]
    [InlineData("Archive")]
    [InlineData("Originals")]
    public async Task ALink_WithNothingToCopyThere_IsNotReported(string linked)
    {
        _fx.AddFolder();
        Directory.CreateDirectory(_fx.Pc("Originals"));
        _fx.Synced("Working", Stav, "v2");
        Link(linked);

        await _fx.SyncAsync();

        AssertNothingElsewhere();
        Assert.Equal(0, _fx.State.Nas.NotCopied);
        Assert.DoesNotContain(_fx.TakeLog(), line => line.Contains(Reason(linked), StringComparison.Ordinal));
    }

    /// <summary>The root folder itself is the path the user gave in Settings; where it leads is the user's choice.</summary>
    [Fact]
    public async Task TheRootFolderItself_MayBeALink()
    {
        _fx.OnPc($@"Working\{Stav}", "v2");
        TempWorkspace.CreateJunction(_fx.Group.NasRoot, Elsewhere);

        await _fx.SyncAsync();

        Assert.Equal("v2", File.ReadAllText(Path.Combine(Elsewhere, "Working", Stav)));
        Assert.Equal(0, _fx.State.Nas.NotCopied);
    }

    // ------------------------------------------------------------------ The writer looks itself

    /// <summary>A year in Archive that is a link: the backup of that year is not copied and the old item stays in Backup; this year's backup is copied.</summary>
    [Fact]
    public async Task AYearOfTheArchive_IsNotWrittenThrough()
    {
        _fx.OnPc($@"Backup\{ThisYearsBackup}", "v1");
        _fx.OnPc($@"Archive\2025\{LastYearsBackup}", "v0");
        _fx.OnNas($@"Backup\{OldBackup}", "stará");
        Link("Archive", "2025");

        await _fx.SyncAsync();

        AssertNothingElsewhere();
        Assert.Equal("stará", File.ReadAllText(_fx.Nas("Backup", OldBackup)));
        Assert.Equal("v1", File.ReadAllText(_fx.Nas("Backup", ThisYearsBackup)));
        var log = _fx.TakeLog();
        Assert.Contains("Warning: " + TextFormat.Format(Strings.Log_NotMovedToArchive, _fx.Nas("Backup", OldBackup), Reason("Archive", "2025")), log);
        Assert.Contains(NotCopied("Stav sklepu", LastYearsBackup, Reason("Archive", "2025"), "Error"), log);
    }

    /// <summary>
    /// The copy that something else changed cannot be saved to Backup, so it is not overwritten. The yearly move does not run
    /// either: it would take the old items away from where the link leads.
    /// </summary>
    [Theory]
    [InlineData("Backup")]
    [InlineData("Archive")]
    public async Task AChangedCopy_IsNotOverwritten_WhenItsBackupWouldGoThroughALink(string linked)
    {
        _fx.Synced("Working", Stav, "v1");
        _fx.OnNas($@"Working\{Stav}", "z notebooku", NasFixture.Later);
        _fx.OnPc($@"Working\{Stav}", "v2", NasFixture.Later.AddHours(1));
        Link(linked);
        TempWorkspace.WriteFile(Path.Combine(Elsewhere, OldBackup), "cizí", NasFixture.Earlier);
        var before = _fx.Ws.DetailedSnapshot(Elsewhere);

        await _fx.SyncAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(Elsewhere));
        Assert.Equal("z notebooku", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Contains(NotCopied("Stav sklepu", "Working", TextFormat.Format(Strings.Reason_NasBackupFailed, _fx.Nas("Backup"), Reason(linked)), "Error"), _fx.TakeLog());
    }

    /// <summary>A link that appeared after the comparison, also above a folder that is still missing.</summary>
    [Theory]
    [InlineData("Current", Stav)]
    [InlineData(@"Originals\Sklep", @"Horní\Román B1.jpg")]
    public async Task ALinkCreatedAfterTheComparison_IsNotWrittenThrough(string folder, string file)
    {
        _fx.AddFolder();
        _fx.OnPc($@"{folder}\{file}", "v2");
        Directory.CreateDirectory(_fx.Group.NasRoot);
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.NasRootCheck)
                Link(folder);
        };

        await _fx.SyncAsync();

        AssertNothingElsewhere();
        Assert.Contains(_fx.TakeLog(), line => line.StartsWith("Error: ", StringComparison.Ordinal) && line.EndsWith(Reason(folder), StringComparison.Ordinal));
        Assert.Equal(1, _fx.State.Nas.NotCopied);
    }

    /// <summary>
    /// The folder was missing when it was looked at and somebody made a link there before the synchronization created it:
    /// what was found is remembered for the whole synchronization, so it is looked at again (docs/rozbor_m4b.md, 3.4).
    /// </summary>
    [Fact]
    public async Task ALinkCreatedInsteadOfTheMissingFolder_IsNotWrittenThrough()
    {
        _fx.AddFolder();
        _fx.OnPc(@"Originals\Sklep\Román B1.jpg", "B1");
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.FolderCreate && path == _fx.Nas("Originals"))
                Link("Originals");
        };

        await _fx.SyncAsync();

        AssertNothingElsewhere();
        Assert.Contains(NotCopied("Originals", @"Sklep\Román B1.jpg", Reason("Originals"), "Error"), _fx.TakeLog());
        Assert.Equal(1, _fx.State.Nas.NotCopied);
    }

    // ------------------------------------------------------------------ The listing of the root folder

    /// <summary>When the links cannot be found out, nothing is written to the group and the log has the reason.</summary>
    [Fact]
    public async Task ARootFolderThatCannotBeRead_SkipsTheGroup()
    {
        _fx.OnPc($@"Working\{Stav}", "v2");
        Directory.CreateDirectory(_fx.Group.NasRoot);

        using var reader = new HangingCheckReader();
        reader.Fail(_fx.Group.NasRoot, new UnauthorizedAccessException("přístup odepřen"));

        await _fx.SyncAsync(service: _fx.Service(reader));

        Assert.Empty(_fx.FilesOnNas());
        Assert.Contains(NotCopied("UKÁZKA 1", _fx.Group.NasRoot, "přístup odepřen", "Error"), _fx.TakeLog());
    }
}
