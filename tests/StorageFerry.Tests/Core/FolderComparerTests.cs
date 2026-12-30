// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The comparison of a file in a managed folder without any read (docs/rozbor_m3b.md, 4.4 and 4.5): each row of the
/// tables as one case, the tolerance of 2 s, the SHA-256 only when needed, and the summary of a folder (5.2).
/// </summary>
public sealed class FolderComparerTests
{
    private const string Hash = "4F1C";
    private const string OtherHash = "9B2D";
    private const long Size = 52_000;
    private static readonly DateTime Downloaded = new(2026, 12, 1, 13, 20, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2026, 12, 8, 14, 10, 0, DateTimeKind.Utc);

    private static FolderEntry Entry(long length = Size, DateTime? time = null) => new("Román A1.jpg", length, time ?? Downloaded, FileAttributes.Archive);

    private static FolderFileBaseline Baseline() => new()
    {
        ServerLastWriteUtc = Downloaded,
        ServerLength = Size,
        PcLastWriteUtc = Downloaded,
        PcLength = Size,
        Hash = Hash,
    };

    private static FolderComparison Compare(FolderEntry? server, FolderEntry? pc, FolderFileBaseline? baseline, string? pcHash = null) =>
        FolderComparer.Compare(server, pc, baseline, pcHash);

    // ---------- Without a baseline (4.4 rows 1–3, 4.5) ----------

    [Fact]
    public void OnlyOnServer_IsNewOnServer()
    {
        var result = Compare(Entry(), null, null);

        Assert.Equal(new FolderComparison(FolderFileState.NewOnServer, false, false, false, false), result);
    }

    [Fact]
    public void OnlyOnPc_IsNewOnPc()
    {
        var result = Compare(null, Entry(), null);

        Assert.Equal(new FolderComparison(FolderFileState.NewOnPc, false, false, false, false), result);
    }

    [Fact]
    public void Takeover_SameSizeAndTimeWithinTwoSeconds_IsUnchangedAndNeedsItsBaseline()
    {
        var result = Compare(Entry(), Entry(time: Downloaded.AddSeconds(1.5)), null);

        Assert.Equal(FolderFileState.Unchanged, result.State);
        Assert.False(result.HasBaseline);
        Assert.True(result.NeedsBaseline);
    }

    [Fact]
    public void Takeover_SameSizeOtherTime_IsNotCompared()
    {
        var result = Compare(Entry(), Entry(time: Later), null);

        Assert.Equal(FolderFileState.NotCompared, result.State);
        Assert.False(result.NeedsBaseline);
    }

    [Fact]
    public void Takeover_OtherSize_IsConflictEvenWithTheSameTime()
    {
        var result = Compare(Entry(), Entry(length: Size + 1), null);

        Assert.Equal(FolderFileState.Conflict, result.State);
        Assert.False(result.HasBaseline);
        Assert.False(result.NeedsBaseline);
    }

    // ---------- With a baseline (4.4 rows 4–11) ----------

    [Fact]
    public void Baseline_NothingChanged_IsUnchangedWithoutReadingThePc()
    {
        Assert.False(FolderComparer.NeedsPcHash(Entry(), Baseline()));

        var result = Compare(Entry(), Entry(), Baseline());

        Assert.Equal(new FolderComparison(FolderFileState.Unchanged, false, false, true, false), result);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(100, 0)]
    [InlineData(-100, 3)]
    public void Baseline_ServerChanged_IsChangedOnServer(long sizeChange, int minutesLater)
    {
        var result = Compare(Entry(Size + sizeChange, Downloaded.AddMinutes(minutesLater)), Entry(), Baseline());

        Assert.Equal(new FolderComparison(FolderFileState.ChangedOnServer, true, false, true, false), result);
    }

    [Fact]
    public void Baseline_PcChanged_IsChangedOnPc()
    {
        var pc = Entry(Size + 20, Later);
        Assert.True(FolderComparer.NeedsPcHash(pc, Baseline()));

        var result = Compare(Entry(), pc, Baseline(), OtherHash);

        Assert.Equal(new FolderComparison(FolderFileState.ChangedOnPc, false, true, true, false), result);
    }

    [Fact]
    public void Baseline_PcSavedAgainWithTheSameContent_IsUnchangedAndNeedsANewBaseline()
    {
        var result = Compare(Entry(), Entry(time: Later), Baseline(), Hash.ToLowerInvariant());

        Assert.Equal(FolderFileState.Unchanged, result.State);
        Assert.False(result.PcChanged);
        Assert.True(result.NeedsBaseline);
    }

    [Fact]
    public void Baseline_PcDiffersAndItsHashIsNotKnown_CountsAsChanged()
    {
        var result = Compare(Entry(), Entry(time: Later), Baseline(), pcHash: null);

        Assert.Equal(FolderFileState.ChangedOnPc, result.State);
    }

    [Fact]
    public void Baseline_BothChangedAndNowTheSameSizeAndTime_IsUnchangedAndNeedsANewBaseline()
    {
        // Made the same by hand, or saved before a crash (4.4).
        var result = Compare(Entry(Size + 20, Later), Entry(Size + 20, Later.AddSeconds(1)), Baseline(), OtherHash);

        Assert.Equal(new FolderComparison(FolderFileState.Unchanged, true, true, true, true), result);
    }

    [Fact]
    public void Baseline_BothChangedSameSizeOtherTime_IsNotCompared()
    {
        var result = Compare(Entry(Size + 20, Later), Entry(Size + 20, Later.AddMinutes(10)), Baseline(), OtherHash);

        Assert.Equal(new FolderComparison(FolderFileState.NotCompared, true, true, true, false), result);
    }

    [Fact]
    public void Baseline_BothChangedOtherSize_IsConflict()
    {
        var result = Compare(Entry(Size + 20, Later), Entry(Size - 30, Later.AddMinutes(-5)), Baseline(), OtherHash);

        Assert.Equal(new FolderComparison(FolderFileState.Conflict, true, true, true, false), result);
    }

    [Fact]
    public void Baseline_NotOnPc_IsDeletedOnPc()
    {
        var result = Compare(Entry(), null, Baseline());

        Assert.Equal(FolderFileState.DeletedOnPc, result.State);
        Assert.True(result.HasBaseline);
        Assert.False(result.ChangedOnOtherSide);
    }

    [Fact]
    public void Baseline_NotOnPcAndChangedOnServer_SaysSo()
    {
        var result = Compare(Entry(time: Later), null, Baseline());

        Assert.Equal(FolderFileState.DeletedOnPc, result.State);
        Assert.True(result.ChangedOnOtherSide);
    }

    [Fact]
    public void Baseline_NotOnServer_IsDeletedOnServer()
    {
        var result = Compare(null, Entry(), Baseline());

        Assert.Equal(FolderFileState.DeletedOnServer, result.State);
        Assert.False(result.ChangedOnOtherSide);
    }

    [Fact]
    public void Baseline_NotOnServerAndChangedOnPc_SaysSo()
    {
        var result = Compare(null, Entry(time: Later), Baseline(), OtherHash);

        Assert.Equal(FolderFileState.DeletedOnServer, result.State);
        Assert.True(result.ChangedOnOtherSide);
    }

    [Fact]
    public void Baseline_NotOnServerAndPcSavedAgainWithTheSameContent_IsNotChangedOnTheOtherSide()
    {
        var result = Compare(null, Entry(time: Later), Baseline(), Hash);

        Assert.Equal(FolderFileState.DeletedOnServer, result.State);
        Assert.False(result.ChangedOnOtherSide);
    }

    [Fact]
    public void NeitherSide_Throws() =>
        Assert.Throws<ArgumentException>(() => Compare(null, null, Baseline()));

    // ---------- Tolerance and the SHA-256 ----------

    [Theory]
    [InlineData(1, false)]
    [InlineData(-1.9, false)]
    [InlineData(3, true)]
    [InlineData(-60, true)]
    public void ServerTime_IsComparedWithinTwoSeconds(double seconds, bool changed)
    {
        var result = Compare(Entry(time: Downloaded.AddSeconds(seconds)), Entry(), Baseline());

        Assert.Equal(changed ? FolderFileState.ChangedOnServer : FolderFileState.Unchanged, result.State);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(3, true)]
    public void PcHash_IsNeededOnlyWhenTheTimeDiffersByTwoSecondsOrMore(double seconds, bool needed) =>
        Assert.Equal(needed, FolderComparer.NeedsPcHash(Entry(time: Downloaded.AddSeconds(seconds)), Baseline()));

    [Fact]
    public void PcHash_IsNeededWhenTheSizeDiffers() =>
        Assert.True(FolderComparer.NeedsPcHash(Entry(length: Size + 1), Baseline()));

    [Fact]
    public void PcHash_IsNotNeededWithoutABaselineOrWithoutACopy()
    {
        Assert.False(FolderComparer.NeedsPcHash(Entry(time: Later), null));
        Assert.False(FolderComparer.NeedsPcHash(null, Baseline()));
    }

    // ---------- Check on the PC only (4.6) ----------

    [Fact]
    public void Local_CopyWithoutBaseline_IsNewOnPc() =>
        Assert.Equal(FolderFileState.NewOnPc, FolderComparer.CompareLocal(Entry(), null, null).State);

    [Fact]
    public void Local_BaselineWithoutCopy_IsDeletedOnPc() =>
        Assert.Equal(FolderFileState.DeletedOnPc, FolderComparer.CompareLocal(null, Baseline(), null).State);

    [Fact]
    public void Local_ChangedCopy_IsChangedOnPc() =>
        Assert.Equal(FolderFileState.ChangedOnPc, FolderComparer.CompareLocal(Entry(time: Later), Baseline(), OtherHash).State);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Local_CopyAsItsBaseline_IsNotChecked(bool savedAgain)
    {
        var result = FolderComparer.CompareLocal(Entry(time: savedAgain ? Later : Downloaded), Baseline(), savedAgain ? Hash : null);

        Assert.Equal(FolderFileState.NotChecked, result.State);
    }

    [Fact]
    public void Local_NeitherCopyNorBaseline_Throws() =>
        Assert.Throws<ArgumentException>(() => FolderComparer.CompareLocal(null, null, null));

    // ---------- Summary of a folder (5.2) ----------

    public static TheoryData<FolderFileState[], ManagedFolderState> Summaries => new()
    {
        { [FolderFileState.Unchanged, FolderFileState.Conflict, FolderFileState.NewOnServer, FolderFileState.NewOnPc], ManagedFolderState.Conflict },
        { [FolderFileState.NewOnServer, FolderFileState.ChangedOnPc, FolderFileState.DeletedOnPc], ManagedFolderState.DownloadAndUpload },
        { [FolderFileState.NotCompared, FolderFileState.NewOnPc], ManagedFolderState.DownloadAndUpload },
        { [FolderFileState.ChangedOnServer, FolderFileState.Unchanged, FolderFileState.DeletedOnServer], ManagedFolderState.ToDownload },
        { [FolderFileState.NotCompared], ManagedFolderState.ToDownload },
        { [FolderFileState.NewOnServer], ManagedFolderState.ToDownload },
        { [FolderFileState.ChangedOnPc, FolderFileState.DeletedOnServer], ManagedFolderState.ToUpload },
        { [FolderFileState.NewOnPc, FolderFileState.Locked, FolderFileState.Error], ManagedFolderState.ToUpload },
        { [FolderFileState.DeletedOnServer, FolderFileState.Unchanged], ManagedFolderState.Deleted },
        { [FolderFileState.DeletedOnPc], ManagedFolderState.Deleted },
        { [FolderFileState.Unchanged, FolderFileState.Locked, FolderFileState.Error], ManagedFolderState.Unchanged },
        { [FolderFileState.Locked], ManagedFolderState.Unchanged },
        { [], ManagedFolderState.Unchanged },
    };

    [Theory]
    [MemberData(nameof(Summaries))]
    public void Summary_TakesTheFirstRowThatHolds(FolderFileState[] states, ManagedFolderState expected) =>
        Assert.Equal(expected, FolderComparer.Summarize(states));

    [Theory]
    [InlineData(new FolderFileState[0], ManagedFolderState.NotChecked)]
    [InlineData(new[] { FolderFileState.NotChecked, FolderFileState.Error }, ManagedFolderState.NotChecked)]
    [InlineData(new[] { FolderFileState.NotChecked, FolderFileState.NewOnPc }, ManagedFolderState.ModifiedNotChecked)]
    [InlineData(new[] { FolderFileState.ChangedOnPc }, ManagedFolderState.ModifiedNotChecked)]
    [InlineData(new[] { FolderFileState.DeletedOnPc }, ManagedFolderState.ModifiedNotChecked)]
    public void LocalSummary_IsModifiedWhenSomethingChangedOnThePc(FolderFileState[] states, ManagedFolderState expected) =>
        Assert.Equal(expected, FolderComparer.SummarizeLocal(states));

    // ---------- Colors (5.1 and 5.2) ----------

    [Theory]
    [InlineData(FolderFileState.Unchanged, FileStatusKind.Ok)]
    [InlineData(FolderFileState.NewOnServer, FileStatusKind.Warning)]
    [InlineData(FolderFileState.ChangedOnServer, FileStatusKind.Warning)]
    [InlineData(FolderFileState.NewOnPc, FileStatusKind.Info)]
    [InlineData(FolderFileState.ChangedOnPc, FileStatusKind.Info)]
    [InlineData(FolderFileState.Conflict, FileStatusKind.Error)]
    [InlineData(FolderFileState.NotCompared, FileStatusKind.Neutral)]
    [InlineData(FolderFileState.DeletedOnServer, FileStatusKind.Warning)]
    [InlineData(FolderFileState.DeletedOnPc, FileStatusKind.Warning)]
    [InlineData(FolderFileState.Locked, FileStatusKind.Error)]
    [InlineData(FolderFileState.Error, FileStatusKind.Error)]
    [InlineData(FolderFileState.NotChecked, FileStatusKind.Neutral)]
    public void FileColors(FolderFileState state, FileStatusKind kind) => Assert.Equal(kind, FolderFileResult.KindOf(state));

    [Theory]
    [InlineData(ManagedFolderState.NotChecked, FileStatusKind.Neutral)]
    [InlineData(ManagedFolderState.ModifiedNotChecked, FileStatusKind.Info)]
    [InlineData(ManagedFolderState.WorkingFoldersUnavailable, FileStatusKind.Error)]
    [InlineData(ManagedFolderState.ServerUnavailable, FileStatusKind.Error)]
    [InlineData(ManagedFolderState.ServerFolderMissing, FileStatusKind.Warning)]
    [InlineData(ManagedFolderState.Error, FileStatusKind.Error)]
    [InlineData(ManagedFolderState.Conflict, FileStatusKind.Error)]
    [InlineData(ManagedFolderState.DownloadAndUpload, FileStatusKind.Warning)]
    [InlineData(ManagedFolderState.ToDownload, FileStatusKind.Warning)]
    [InlineData(ManagedFolderState.ToUpload, FileStatusKind.Info)]
    [InlineData(ManagedFolderState.Deleted, FileStatusKind.Warning)]
    [InlineData(ManagedFolderState.Unchanged, FileStatusKind.Ok)]
    public void FolderColors(ManagedFolderState state, FileStatusKind kind) =>
        Assert.Equal(kind, new FolderCheckResult { Folder = new ManagedFolder { Name = "Originals" }, State = state }.Kind);
}
