// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The synchronization of the managed files to the NAS (docs/rozbor_m4.md, 5; reference: NasSyncServiceTests): the copies,
/// the safety net for a copy changed by something else, the backups with the yearly move, an error in every step and
/// somebody at the copy on the NAS between two steps. Everything in a TempWorkspace (CLAUDE.md, rule 8).
/// </summary>
public sealed class NasSyncTests : IDisposable
{
    private const string Stav = "Stav sklepu.ods";
    private const string Vydej = "Měsíční přehled 2026-11.ods";
    private const string StavName = "Stav sklepu";
    private static readonly DateTime LastYear = new(2025, 11, 3, 7, 15, 0, DateTimeKind.Utc);
    private readonly NasFixture _fx = new(Stav, Vydej);

    public void Dispose() => _fx.Dispose();

    private static string Format(string text, params object?[] arguments) => TextFormat.Format(text, arguments);

    private static string Local(DateTime utc) => utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private string Copied(string parts, string name = StavName) => "Success: " + Format(Strings.Log_NasCopied, name, parts, _fx.Group.NasRoot);

    private static string NotCopied(string part, string reason, string name = StavName, string level = "Warning") =>
        level + ": " + Format(Strings.Log_NasNotCopied, name, part, reason);

    private static string Created(string folder) => "Info: " + Format(Strings.Log_FolderCreated, folder);

    private static string Done(int done, int skipped = 0, int failed = 0)
    {
        var summary = new OperationSummary { Done = done, Skipped = skipped, Failed = failed };
        return summary.Level + ": " + Format(Strings.Log_NasSyncDone, summary.Text);
    }

    private static string Backups(int count) => Format(Strings.Log_NasPart_Backups, count);

    private NasCopyState? StateOf(string folder, string name = Stav) =>
        _fx.State.Nas.Find(_fx.File(name).Id, folder == "Working" ? FolderKind.Working : FolderKind.Current, _fx.Nas(folder, name));

    // ------------------------------------------------------------------ Copies (5.1)

    /// <summary>Reference: the first synchronization copies the file; the folders on the NAS are created, also the root folder.</summary>
    [Fact]
    public async Task FirstSync_CreatesTheFoldersAndCopiesBoth()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8", NasFixture.Later);
        _fx.OnPc(@"Current\Stav sklepu.ods", "1.7");

        var result = await _fx.SyncAsync();

        Assert.Equal(NasSyncOutcome.Finished, result.Outcome);
        Assert.Equal(new[] { (@"Current\Stav sklepu.ods", "1.7"), (@"Working\Stav sklepu.ods", "1.8") }, _fx.FilesOnNas().Select(pair => (pair.Key, pair.Value)));
        Assert.Equal(NasFixture.Later, File.GetLastWriteTimeUtc(_fx.Nas("Working", Stav)));
        Assert.Equal(NasFixture.Earlier, File.GetLastWriteTimeUtc(_fx.Nas("Current", Stav)));
        Assert.Equal(
            new[]
            {
                Created(_fx.Group.NasRoot), Created(_fx.Nas("Working")), Created(_fx.Nas("Current")),
                Copied("Working, Current"), Done(1),
            },
            _fx.TakeLog());
        Assert.Empty(_fx.TempFilesLeft());
    }

    [Fact]
    public async Task TheStateRemembersHowTheCopyWasLeft_AndIsSavedAfterEachCopy()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8", NasFixture.Later);
        _fx.OnPc(@"Current\Stav sklepu.ods", "1.7");
        var before = DateTime.UtcNow;

        await _fx.SyncAsync();

        var working = StateOf("Working")!;
        Assert.Equal((NasFixture.Later, 3L, FileOps.ComputeHash(_fx.Pc("Working", Stav))), (working.LastWriteUtc!.Value, working.Length!.Value, working.Hash));
        Assert.Equal(FileOps.ComputeHash(_fx.Pc("Current", Stav)), StateOf("Current")!.Hash);
        Assert.Equal(3, _fx.Saves);
        Assert.InRange(_fx.State.Nas.LastSyncUtc!.Value, before, DateTime.UtcNow);
        Assert.Equal(0, _fx.State.Nas.NotCopied);
    }

    /// <summary>Reference: an unchanged file is not copied again – not even its time on the NAS changes.</summary>
    [Fact]
    public async Task SecondSync_CopiesNothing()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");
        await _fx.SyncAsync();
        _fx.TakeLog();
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Nas, _fx.Ws.Pc);

        var result = await _fx.SyncAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Nas, _fx.Ws.Pc));
        Assert.Equal(new[] { "Success: " + Strings.Log_NasUpToDate }, _fx.TakeLog());
        Assert.Equal(0, result.Summary.Done);
    }

    /// <summary>Reference: a changed file overwrites the copy – without a backup, the NAS is as the application left it.</summary>
    [Fact]
    public async Task ChangedOnPc_IsOverwrittenWithoutABackup_AlsoAfterARestart()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.7");
        await _fx.SyncAsync();
        _fx.RestartWithState();
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        _fx.TakeLog();

        await _fx.SyncAsync();

        Assert.Equal(new[] { (@"Working\Stav sklepu.ods", "1.8 se změnou") }, _fx.FilesOnNas().Select(pair => (pair.Key, pair.Value)));
        Assert.Equal(new[] { Copied("Working"), Done(1) }, _fx.TakeLog());
        Assert.Equal(NasFixture.Later, StateOf("Working")!.LastWriteUtc);
    }

    /// <summary>The newest work goes first: Working of every file before Current of any.</summary>
    [Fact]
    public async Task Working_OfAllFiles_ComesBeforeCurrent()
    {
        foreach (var name in new[] { Stav, Vydej })
        {
            _fx.OnPc(Path.Combine("Working", name), "pracovní");
            _fx.OnPc(Path.Combine("Current", name), "aktuální");
            _fx.OnPc(Path.Combine("Backup", BackupName.For(name, NasFixture.Earlier)), "záloha");
        }

        await _fx.SyncAsync();

        Assert.Equal(
            new[] { _fx.Nas("Working", Stav), _fx.Nas("Working", Vydej), _fx.Nas("Current", Stav), _fx.Nas("Current", Vydej) },
            _fx.Points.Where(point => point.Point == OperationPoint.NasRename).Select(point => point.Path));
        Assert.All(_fx.Points.SkipWhile(point => point.Point != OperationPoint.NasBackup), point => Assert.NotEqual(OperationPoint.NasRename, point.Point));
        Assert.Equal(new[] { Copied("Working, Current, " + Backups(1)), Copied("Working, Current, " + Backups(1), "Měsíční přehled 2026-11"), Done(2) }, _fx.TakeLog().TakeLast(3));
    }

    /// <summary>Reference: a file missing on the PC is skipped. Its copy stays and the manual synchronization names it.</summary>
    [Fact]
    public async Task MissingOnPc_TheCopyStays()
    {
        _fx.Synced("Working", Stav, "1.8");
        _fx.Synced("Current", Stav, "1.8");
        _fx.Synced("Working", Vydej, "přehled");
        File.Delete(_fx.Pc("Working", Stav));
        File.Delete(_fx.Pc("Current", Stav));
        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Nas);

        await _fx.SyncAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Nas));
        Assert.Equal(new[] { "Info: " + Format(Strings.Log_NasMissingOnPc, "Stav sklepu (Working, Current)"), Done(0) }, _fx.TakeLog());
        Assert.Equal(0, _fx.State.Nas.NotCopied);
    }

    [Fact]
    public async Task TheSameWithoutState_IsAdopted_AndLaterOverwrittenWithoutABackup()
    {
        _fx.OnBoth(@"Working\Stav sklepu.ods", "1.7");

        await _fx.SyncAsync();

        Assert.Equal((NasFixture.Earlier, 3L, null), (StateOf("Working")!.LastWriteUtc!.Value, StateOf("Working")!.Length!.Value, StateOf("Working")!.Hash));
        Assert.Equal(new[] { "Success: " + Strings.Log_NasUpToDate }, _fx.TakeLog());

        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        await _fx.SyncAsync();

        Assert.Equal(new[] { @"Working\Stav sklepu.ods" }, _fx.FilesOnNas().Keys);
    }

    /// <summary>Only the time of the copy on the NAS is different: it gets the time of the PC, nothing goes to Backup.</summary>
    [Fact]
    public async Task TheSameContentWithAnotherTime_IsOverwrittenWithoutABackup()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnNas(@"Working\Stav sklepu.ods", "1.8", NasFixture.Later);

        await _fx.SyncAsync();

        Assert.Equal(new[] { @"Working\Stav sklepu.ods" }, _fx.FilesOnNas().Keys);
        Assert.Equal(NasFixture.Earlier, File.GetLastWriteTimeUtc(_fx.Nas("Working", Stav)));
    }

    /// <summary>Open on the PC – in a program that keeps it open and with its lock: the last saved version is copied.</summary>
    [Fact]
    public async Task OpenOnPc_IsCopied()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        TempWorkspace.CreateLibreOfficeLock(_fx.Pc("Working", Stav), "Karel", "PC");
        using var open = new FileStream(_fx.Pc("Working", Stav), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        await _fx.SyncAsync();

        Assert.Equal("1.8", File.ReadAllText(_fx.Nas("Working", Stav)));
    }

    [Fact]
    public async Task LockedOnNas_OnlyThatCopyIsSkipped_AndCounted()
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.Synced("Current", Stav, "1.6");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        _fx.OnPc(@"Current\Stav sklepu.ods", "1.7 ze serveru", NasFixture.Later);
        TempWorkspace.CreateLibreOfficeLock(_fx.Nas("Working", Stav), "Karel", "NOTEBOOK");

        await _fx.SyncAsync();

        Assert.Equal("1.7", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Equal("1.7 ze serveru", File.ReadAllText(_fx.Nas("Current", Stav)));
        Assert.Equal(
            new[] { Copied("Current"), NotCopied("Working", Format(Strings.Reason_NasCopyLocked, ".~lock.Stav sklepu.ods#")), Done(1, skipped: 1) },
            _fx.TakeLog());
        Assert.Equal(1, _fx.State.Nas.NotCopied);

        File.Delete(_fx.Nas("Working", ".~lock.Stav sklepu.ods#"));
        await _fx.SyncAsync();

        Assert.Equal("1.8 se změnou", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Equal(0, _fx.State.Nas.NotCopied);
    }

    // ------------------------------------------------------------------ An error in every step (5.2)

    public static TheoryData<OperationPoint> StepsBeforeTheRename => new()
    {
        OperationPoint.NasFolder,
        OperationPoint.NasReadPc,
        OperationPoint.NasPcRead,
        OperationPoint.NasVerify,
        OperationPoint.NasFinalCheck,
        OperationPoint.NasRename,
    };

    [Theory]
    [MemberData(nameof(StepsBeforeTheRename))]
    public async Task AnErrorInAStep_LeavesTheCopyOnNasAsItWas_AndTheNextSyncCopiesIt(OperationPoint step)
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        _fx.OnPc(@"Working\Měsíční přehled 2026-11.ods", "přehled");
        var nas = _fx.Ws.DetailedSnapshot(_fx.Nas("Working")).Where(line => line.Contains(Stav, StringComparison.Ordinal)).ToList();
        var pc = _fx.Ws.DetailedSnapshot(_fx.Ws.Pc);
        var failed = false;
        _fx.OnPoint = (point, path) =>
        {
            if (point == step && !failed && !path.Contains("přehled", StringComparison.Ordinal))
            {
                failed = true;
                throw new IOException("chyba v kroku");
            }
        };

        await _fx.SyncAsync();

        Assert.True(failed);
        Assert.Equal(nas, _fx.Ws.DetailedSnapshot(_fx.Nas("Working")).Where(line => line.Contains(Stav, StringComparison.Ordinal)));
        Assert.Equal(pc, _fx.Ws.DetailedSnapshot(_fx.Ws.Pc));
        Assert.Empty(_fx.TempFilesLeft());
        Assert.Equal("přehled", File.ReadAllText(_fx.Nas("Working", Vydej)));
        Assert.Equal(new[] { NotCopied("Working", "chyba v kroku", level: "Error"), Copied("Working", "Měsíční přehled 2026-11"), Done(1, failed: 1) }, _fx.TakeLog());
        Assert.Equal(FileOps.ComputeHash(_fx.Nas("Working", Stav)), StateOf("Working")!.Hash);

        await _fx.SyncAsync();

        Assert.Equal("1.8 se změnou", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Equal(new[] { @"Working\Měsíční přehled 2026-11.ods", @"Working\Stav sklepu.ods" }, _fx.FilesOnNas().Keys);
    }

    /// <summary>The application ends between the rename and the saved state: the copies are the same, the next sync adopts them.</summary>
    [Fact]
    public async Task AnEndBeforeTheStateIsSaved_IsAdoptedNextTime()
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        _fx.OnPoint = (point, _) =>
        {
            if (point == OperationPoint.NasState)
                throw new IOException("konec aplikace");
        };
        await _fx.SyncAsync();
        Assert.Equal(NasFixture.Earlier, StateOf("Working")!.LastWriteUtc);
        _fx.OnPoint = null;
        _fx.TakeLog();

        await _fx.SyncAsync();

        Assert.Equal(new[] { "Success: " + Strings.Log_NasUpToDate }, _fx.TakeLog());
        Assert.Equal(NasFixture.Later, StateOf("Working")!.LastWriteUtc);
        Assert.Equal(new[] { (@"Working\Stav sklepu.ods", "1.8 se změnou") }, _fx.FilesOnNas().Select(pair => (pair.Key, pair.Value)));
    }

    /// <summary>The temporary file is not what was written to it: the copy on the NAS is not replaced.</summary>
    [Fact]
    public async Task ADamagedTemporaryFile_IsThrownAway()
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.NasVerify)
                File.WriteAllText(path, "poškozeno");
        };

        await _fx.SyncAsync();

        Assert.Equal("1.7", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Equal(new[] { NotCopied("Working", Strings.Reason_HashMismatch, level: "Error"), Done(0, failed: 1) }, _fx.TakeLog());
        Assert.Empty(_fx.TempFilesLeft());
    }

    // ------------------------------------------------------------------ Somebody between two steps (5.2)

    /// <summary>Saved on the PC while it was read: the half-read copy is thrown away, the next sync takes the new version.</summary>
    [Fact]
    public async Task SavedOnPcDuringTheRead_IsSkipped()
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8", NasFixture.Later);
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.NasPcRead)
                TempWorkspace.WriteFile(path, "1.9", NasFixture.Later.AddMinutes(1));
        };

        await _fx.SyncAsync();

        Assert.Equal("1.7", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Equal(new[] { NotCopied("Working", Strings.Reason_PcCopyChangedWhileReading), Done(0, skipped: 1) }, _fx.TakeLog());
        Assert.Empty(_fx.TempFilesLeft());

        _fx.OnPoint = null;
        await _fx.SyncAsync();
        Assert.Equal("1.9", File.ReadAllText(_fx.Nas("Working", Stav)));
    }

    [Fact]
    public async Task DeletedOnPcAfterTheComparison_IsSkipped()
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8", NasFixture.Later);
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.NasReadPc)
                File.Delete(path);
        };

        await _fx.SyncAsync();

        Assert.Equal("1.7", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Equal(NotCopied("Working", Strings.Reason_PcCopyMissing), _fx.TakeLog()[0]);
    }

    /// <summary>Right before the overwrite somebody saves, opens or deletes the copy on the NAS: it stays, the reason is in the log.</summary>
    [Theory]
    [InlineData("saved", nameof(Strings.Reason_PcCopyChanged_OnNas))]
    [InlineData("opened", nameof(Strings.Reason_NasCopyLocked))]
    [InlineData("deleted", nameof(Strings.Reason_PcCopyMissing_OnNas))]
    public async Task SomebodyAtTheCopyOnNas_RightBeforeTheOverwrite(string what, string reasonKey)
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        _fx.OnPoint = (point, path) =>
        {
            if (point != OperationPoint.NasFinalCheck)
                return;
            if (what == "saved")
                TempWorkspace.WriteFile(path, "odjinud", NasFixture.Later);
            else if (what == "opened")
                TempWorkspace.CreateLibreOfficeLock(path, "Karel", "NOTEBOOK");
            else
                File.Delete(path);
        };

        await _fx.SyncAsync();

        var expected = what switch { "saved" => "odjinud", "opened" => "1.7", _ => null };
        Assert.Equal(expected, File.Exists(_fx.Nas("Working", Stav)) ? File.ReadAllText(_fx.Nas("Working", Stav)) : null);
        var reason = Format(Strings.ResourceManager.GetString(reasonKey, Strings.Culture)!, ".~lock.Stav sklepu.ods#");
        Assert.Equal(new[] { NotCopied("Working", reason), Done(0, skipped: 1) }, _fx.TakeLog());
        Assert.Empty(_fx.TempFilesLeft());
    }

    /// <summary>A new copy never replaces a file that appeared meanwhile, not even between the last look and the rename.</summary>
    [Fact]
    public async Task AppearedOnNas_IsNotReplaced()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8");
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.NasRename)
                TempWorkspace.WriteFile(path, "odjinud", NasFixture.Later);
        };

        await _fx.SyncAsync();

        Assert.Equal("odjinud", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Contains(NotCopied("Working", Strings.Reason_AppearedOnPc_OnNas), _fx.TakeLog());
        Assert.Empty(_fx.TempFilesLeft());
    }

    /// <summary>Held open without sharing the deletion (as Windows programs do): three attempts, then it stays.</summary>
    [Fact]
    public async Task ACopyOnNasHeldOpen_StaysAfterThreeAttempts()
    {
        _fx.Synced("Working", Stav, "1.7");
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 se změnou", NasFixture.Later);
        using (new FileStream(_fx.Nas("Working", Stav), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            await _fx.SyncAsync();

        Assert.Equal("1.7", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Equal(new[] { NotCopied("Working", Strings.Reason_TargetInUse), Done(0, skipped: 1) }, _fx.TakeLog());
        Assert.Empty(_fx.TempFilesLeft());
    }

    // ------------------------------------------------------------------ The safety net (5.3)

    [Theory]
    [InlineData("Working", true)]
    [InlineData("Working", false)]
    [InlineData("Current", true)]
    public async Task ChangedBySomethingElse_IsSavedToBackupOnNasFirst(string folder, bool synced)
    {
        _fx.OnBoth(Path.Combine(folder, Stav), "1.7");
        if (synced)
            _fx.RecordFile(folder, Stav);
        _fx.OnPc(Path.Combine(folder, Stav), "1.8 z PC", NasFixture.Later);
        var saved = NasFixture.Later.AddHours(4);
        _fx.OnNas(Path.Combine(folder, Stav), "práce z notebooku", saved);

        await _fx.SyncAsync();

        var backup = Path.Combine("Backup", BackupName.For(Stav, saved));
        Assert.Equal(new[] { (backup, "práce z notebooku"), (Path.Combine(folder, Stav), "1.8 z PC") }, _fx.FilesOnNas().Select(pair => (pair.Key, pair.Value)).OrderBy(pair => pair.Key, StringComparer.Ordinal));
        Assert.Equal(saved, File.GetLastWriteTimeUtc(_fx.Nas(backup)));
        Assert.Equal(
            new[]
            {
                Created(_fx.Nas("Backup")),
                "Warning: " + Format(synced ? Strings.Log_NasCopyKept_Changed : Strings.Log_NasCopyKept_Unknown, StavName, folder, Local(saved), _fx.Nas(backup)),
                Copied(folder),
                Done(1),
            },
            _fx.TakeLog());
        Assert.Equal(NasFixture.Later, StateOf(folder)!.LastWriteUtc);
        Assert.Equal(0, _fx.State.Nas.NotCopied);
    }

    /// <summary>The notebook in the temporary mode saved the same version there before: it is not doubled, only an information.</summary>
    [Fact]
    public async Task ChangedBySomethingElse_WithTheSameBackupOnNas_IsNotDoubled()
    {
        var saved = NasFixture.Later.AddHours(4);
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 z PC", NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", "starší verze ze serveru", saved);
        var backup = Path.Combine("Backup", BackupName.For(Stav, saved));
        _fx.OnNas(backup, "starší verze ze serveru", saved);

        await _fx.SyncAsync();

        Assert.Equal(new[] { backup, @"Working\Stav sklepu.ods" }, _fx.FilesOnNas().Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "Info: " + Format(Strings.Log_BackupAlreadyThere, StavName, _fx.Nas(backup)), Copied("Working"), Done(1) }, _fx.TakeLog());
        Assert.Equal("1.8 z PC", File.ReadAllText(_fx.Nas("Working", Stav)));
    }

    [Fact]
    public async Task ChangedBySomethingElse_WithAnotherBackupOfTheSameTime_GetsANumber()
    {
        var saved = NasFixture.Later.AddHours(4);
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 z PC", NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", "práce z notebooku", saved);
        var name = BackupName.For(Stav, saved);
        _fx.OnNas(Path.Combine("Backup", name), "jiná záloha", saved);

        await _fx.SyncAsync();

        Assert.Equal("jiná záloha", File.ReadAllText(_fx.Nas("Backup", name)));
        Assert.Equal("práce z notebooku", File.ReadAllText(_fx.Nas("Backup", BackupName.WithNumber(name, 2))));
    }

    /// <summary>Without the backup nothing is overwritten, whatever stopped it: the folder, the copy or its check.</summary>
    [Theory]
    [InlineData(OperationPoint.NasKeepCopy)]
    [InlineData(OperationPoint.FolderCreate)]
    [InlineData(OperationPoint.TempWritten)]
    public async Task TheBackupFails_TheCopyIsNotOverwritten(OperationPoint step)
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 z PC", NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", "práce z notebooku", NasFixture.Later.AddHours(4));
        var before = _fx.Ws.DetailedSnapshot(_fx.Nas("Working"));
        _fx.OnPoint = (point, _) =>
        {
            if (point == step)
                throw new IOException("plný disk");
        };

        await _fx.SyncAsync();

        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Nas("Working")));
        Assert.Equal(new[] { @"Working\Stav sklepu.ods" }, _fx.FilesOnNas().Keys);
        Assert.Contains(NotCopied("Working", Format(Strings.Reason_NasBackupFailed, _fx.Nas("Backup"), "plný disk"), level: "Error"), _fx.TakeLog());
        Assert.DoesNotContain(_fx.Points, point => point.Point == OperationPoint.NasRename);
    }

    /// <summary>Saved again after it was saved to Backup – even with the same size and within 2 s: not overwritten, next time it goes to Backup too.</summary>
    [Fact]
    public async Task SavedOnNasAgainAfterItsBackup_IsNotOverwritten()
    {
        var saved = NasFixture.Later.AddHours(4);
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 z PC", NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", "práce A", saved);
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.NasFinalCheck)
                TempWorkspace.WriteFile(path, "práce B", saved.AddSeconds(1));
        };

        await _fx.SyncAsync();

        Assert.Equal("práce B", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Contains(NotCopied("Working", Strings.Reason_PcCopyChanged_OnNas), _fx.TakeLog());

        _fx.OnPoint = null;
        await _fx.SyncAsync();

        Assert.Equal(new[] { "1.8 z PC", "práce A", "práce B" }, _fx.FilesOnNas().Values.Order(StringComparer.Ordinal));
    }

    /// <summary>Changed or opened between the comparison and the backup: nothing is saved under a wrong time, nothing is overwritten.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SomebodyAtTheCopy_BeforeItsBackup(bool opened)
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 z PC", NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", "práce A", NasFixture.Later.AddHours(4));
        _fx.OnPoint = (point, path) =>
        {
            if (point != OperationPoint.NasFolder)
                return;
            if (opened)
                TempWorkspace.CreateLibreOfficeLock(path, "Karel", "NOTEBOOK");
            else
                TempWorkspace.WriteFile(path, "práce B", NasFixture.Later.AddHours(5));
        };

        await _fx.SyncAsync();

        Assert.Equal(opened ? "práce A" : "práce B", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.False(Directory.Exists(_fx.Nas("Backup")));
        Assert.Contains(NotCopied("Working", opened ? Format(Strings.Reason_NasCopyLocked, ".~lock.Stav sklepu.ods#") : Strings.Reason_PcCopyChanged_OnNas), _fx.TakeLog());
    }

    // ------------------------------------------------------------------ Backups (5.4)

    [Fact]
    public async Task MissingBackups_AreCopiedFromBackupAndArchive_OnlyOnce()
    {
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30 (2).ods", "1.7 jinak");
        _fx.OnPc(@"Archive\2025\Stav sklepu 2025-11-03-08-15.ods", "1.2", LastYear);
        _fx.OnPc(@"Backup\Poznámky.txt", "zůstane na PC");
        _fx.OnPc(@"Backup\2026-10-15\Stav sklepu 2026-10-15-10-00.ods", "zůstane na PC");

        await _fx.SyncAsync();

        Assert.Equal(
            new[]
            {
                (@"Archive\2025\Stav sklepu 2025-11-03-08-15.ods", "1.2"),
                (@"Backup\Stav sklepu 2026-12-12-10-30 (2).ods", "1.7 jinak"),
                (@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7"),
            },
            _fx.FilesOnNas().Select(pair => (pair.Key, pair.Value)));
        Assert.Equal(LastYear, File.GetLastWriteTimeUtc(_fx.Nas("Archive", "2025", "Stav sklepu 2025-11-03-08-15.ods")));
        Assert.Equal(new[] { Copied(Backups(3)), Done(1) }, _fx.TakeLog().TakeLast(2));

        var before = _fx.Ws.DetailedSnapshot(_fx.Ws.Nas);
        await _fx.SyncAsync();
        Assert.Equal(before, _fx.Ws.DetailedSnapshot(_fx.Ws.Nas));
        Assert.Equal(new[] { "Success: " + Strings.Log_NasUpToDate }, _fx.TakeLog());
    }

    /// <summary>The yearly move on the NAS: once before the first backup of the group, with its lines in the log.</summary>
    [Fact]
    public async Task ABackupOfTheNewYear_MovesTheOldItemsOnNasToArchive()
    {
        _fx.OnNas(@"Backup\Stav sklepu 2025-11-03-08-15.ods", "1.2", LastYear);
        _fx.OnNas(@"Backup\2025-10-15\cokoli.txt", "stará složka", LastYear);
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");
        _fx.OnPc(@"Backup\Měsíční přehled 2026-11 2026-12-12-10-30.ods", "přehled");
        _fx.OnPc(@"Archive\2025\Stav sklepu 2025-11-03-08-15.ods", "1.2", LastYear);

        await _fx.SyncAsync();

        Assert.Equal(
            new[]
            {
                @"Archive\2025\2025-10-15\cokoli.txt",
                @"Archive\2025\Stav sklepu 2025-11-03-08-15.ods",
                @"Backup\Měsíční přehled 2026-11 2026-12-12-10-30.ods",
                @"Backup\Stav sklepu 2026-12-12-10-30.ods",
            },
            _fx.FilesOnNas().Keys.Order(StringComparer.Ordinal));
        var log = _fx.TakeLog();
        Assert.Equal(
            new[]
            {
                "Info: " + Format(Strings.Log_MovedToArchive, _fx.Nas("Backup", "2025-10-15"), _fx.Nas("Archive", "2025", "2025-10-15")),
                "Info: " + Format(Strings.Log_MovedToArchive, _fx.Nas("Backup", "Stav sklepu 2025-11-03-08-15.ods"), _fx.Nas("Archive", "2025", "Stav sklepu 2025-11-03-08-15.ods")),
            },
            log.Take(2).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { Copied(Backups(1)), Copied(Backups(1), "Měsíční přehled 2026-11"), Done(2) }, log.Skip(2));
    }

    /// <summary>The safety net of a copy saved last year: after the move its backup lies in Archive of its year.</summary>
    [Fact]
    public async Task ChangedBySomethingElseLastYear_GoesToArchive_WhenBackupHasTheNewYear()
    {
        _fx.OnPc(@"Working\Stav sklepu.ods", "1.8 z PC", NasFixture.Later);
        _fx.OnNas(@"Working\Stav sklepu.ods", "loňská práce", LastYear);
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");

        await _fx.SyncAsync();

        Assert.Equal("loňská práce", File.ReadAllText(_fx.Nas("Archive", "2025", BackupName.For(Stav, LastYear))));
        Assert.Equal("1.8 z PC", File.ReadAllText(_fx.Nas("Working", Stav)));
        Assert.Equal("1.7", File.ReadAllText(_fx.Nas("Backup", "Stav sklepu 2026-12-12-10-30.ods")));
    }

    /// <summary>A backup that fails does not stop the others and leaves nothing behind; the next sync adds it.</summary>
    [Theory]
    [InlineData(OperationPoint.NasBackup)]
    [InlineData(OperationPoint.TempWritten)]
    public async Task ABackupThatFails_FollowsNextTime(OperationPoint step)
    {
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-13-10-30.ods", "1.8");
        var failed = false;
        _fx.OnPoint = (point, _) =>
        {
            if (point == step && !failed)
            {
                failed = true;
                throw new IOException("chyba v kroku");
            }
        };

        await _fx.SyncAsync();

        Assert.Equal(new[] { @"Backup\Stav sklepu 2026-12-13-10-30.ods" }, _fx.FilesOnNas().Keys);
        Assert.Equal(new[] { Copied(Backups(1)), NotCopied("Stav sklepu 2026-12-12-10-30.ods", "chyba v kroku", level: "Error"), Done(1, failed: 1) }, _fx.TakeLog().TakeLast(3));

        await _fx.SyncAsync();
        Assert.Equal(2, _fx.FilesOnNas().Count);
    }

    /// <summary>A name taken meanwhile is not overwritten: the backups are only added.</summary>
    [Fact]
    public async Task ABackup_NeverReplacesAFile()
    {
        _fx.OnPc(@"Backup\Stav sklepu 2026-12-12-10-30.ods", "1.7");
        _fx.OnPoint = (point, path) =>
        {
            if (point == OperationPoint.TempWritten)
                TempWorkspace.WriteFile(_fx.Nas("Backup", "Stav sklepu 2026-12-12-10-30.ods"), "odjinud", NasFixture.Later);
        };
        await _fx.SyncAsync();
        Assert.Equal(new[] { (@"Backup\Stav sklepu 2026-12-12-10-30.ods", "odjinud") }, _fx.FilesOnNas().Select(pair => (pair.Key, pair.Value)));

        _fx.OnPoint = null;
        await _fx.SyncAsync();

        Assert.Equal(new[] { "1.7", "odjinud" }, _fx.FilesOnNas().Values);
        Assert.Equal("1.7", File.ReadAllText(_fx.Nas("Backup", "Stav sklepu 2026-12-12-10-30 (2).ods")));
    }
}
