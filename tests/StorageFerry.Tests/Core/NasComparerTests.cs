// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The decision about one copy on the NAS without any read (docs/rozbor_m4.md, 5.1 and 6.1): each row of the tables, the
/// tolerance of 2 s and the SHA-256 only when the time and the size do not settle it.
/// </summary>
public sealed class NasComparerTests
{
    private const string Hash = "4F1C";
    private const string OtherHash = "9B2D";
    private const long Size = 48_213;
    private static readonly DateTime Synced = new(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2026, 12, 13, 14, 20, 0, DateTimeKind.Utc);

    private static FileFacts Copy(DateTime? time = null, long length = Size) => new(true, length, time ?? Synced);

    private static NasCopyFacts State(string? hash = Hash, long length = Size) => new() { LastWriteUtc = Synced, Length = length, Hash = hash };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NotOnPc_CopiesNothing(bool onNas) =>
        Assert.Equal(NasDecision.NotOnPc, NasComparer.ByFacts(FileFacts.Missing, onNas ? Copy() : FileFacts.Missing, State()));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NotOnNas_IsNew_AlsoAfterTheCopyWasDeletedThere(bool withState) =>
        Assert.Equal(NasDecision.New, NasComparer.ByFacts(Copy(), FileFacts.Missing, withState ? State() : null));

    [Fact]
    public void TheSameWithState_IsUnchanged() =>
        Assert.Equal(NasDecision.Unchanged, NasComparer.ByFacts(Copy(), Copy(), State()));

    [Fact]
    public void TheSameWithoutState_IsAdopted() =>
        Assert.Equal(NasDecision.Adopt, NasComparer.ByFacts(Copy(), Copy(), null));

    /// <summary>The copy on the NAS was replaced by the same version as on the PC by hand: only the state is behind.</summary>
    [Fact]
    public void TheSameWithAnotherState_IsAdopted() =>
        Assert.Equal(NasDecision.Adopt, NasComparer.ByFacts(Copy(Later), Copy(Later), State()));

    [Theory]
    [InlineData(1.9, NasDecision.Unchanged)]
    [InlineData(-1.9, NasDecision.Unchanged)]
    [InlineData(2.0, NasDecision.Overwrite)]
    public void TheTimes_AreComparedWithinTwoSeconds(double seconds, NasDecision expected) =>
        Assert.Equal(expected, NasComparer.ByFacts(Copy(Synced.AddSeconds(seconds)), Copy(), State()));

    [Theory]
    [InlineData(Size)]
    [InlineData(Size + 10)]
    public void ChangedOnPc_WhileTheNasIsAsLeft_IsOverwritten(long length) =>
        Assert.Equal(NasDecision.Overwrite, NasComparer.ByFacts(Copy(Later, length), Copy(), State()));

    /// <summary>An adopted copy has no SHA-256; the size and the time are enough.</summary>
    [Fact]
    public void ChangedOnPc_AfterAnAdoption_IsOverwritten() =>
        Assert.Equal(NasDecision.Overwrite, NasComparer.ByFacts(Copy(Later, Size + 10), Copy(), State(hash: null)));

    [Fact]
    public void AnotherSizeThanPcAndState_IsChangedElsewhere_WithoutReadingTheContent()
    {
        var nas = Copy(Later, Size + 10);

        Assert.Equal(NasDecision.ChangedElsewhere, NasComparer.ByFacts(Copy(), nas, State()));
        Assert.Equal(NasDecision.ChangedElsewhere, NasComparer.ByFacts(Copy(), nas, null));
        Assert.False(NasComparer.NeedsPcHash(Copy(), nas));
    }

    [Theory]
    [InlineData(Size, true)]
    [InlineData(Size + 10, false)]
    public void TheSizeOfThePcOrOfTheState_NeedsTheContent(long pcLength, bool needsPcHash)
    {
        var pc = Copy(Later.AddHours(1), pcLength);
        var nas = Copy(Later);

        Assert.Equal(NasDecision.CompareContent, NasComparer.ByFacts(pc, nas, State()));
        Assert.Equal(needsPcHash, NasComparer.NeedsPcHash(pc, nas));
    }

    /// <summary>Without the SHA-256 in the state there is nothing to compare the content with but the copy on the PC.</summary>
    [Fact]
    public void TheSizeOfAnAdoptedState_DoesNotNeedTheContent() =>
        Assert.Equal(NasDecision.ChangedElsewhere, NasComparer.ByFacts(Copy(Later, Size + 10), Copy(Later), State(hash: null)));

    [Theory]
    [InlineData(Hash, Hash, OtherHash, NasDecision.SameContent)]
    [InlineData(Hash, OtherHash, Hash, NasDecision.SameContent)]
    [InlineData(Hash, null, "4f1c", NasDecision.SameContent)]
    [InlineData(Hash, OtherHash, OtherHash, NasDecision.ChangedElsewhere)]
    [InlineData(Hash, OtherHash, null, NasDecision.ChangedElsewhere)]
    public void TheContent_OfThePcOrOfTheLastSync_IsNotChangedElsewhere(string nasHash, string? pcHash, string? stateHash, NasDecision expected) =>
        Assert.Equal(expected, NasComparer.ByContent(nasHash, pcHash, State(stateHash)));

    [Fact]
    public void TheContent_WithoutState_IsComparedWithThePc()
    {
        Assert.Equal(NasDecision.SameContent, NasComparer.ByContent(Hash, Hash, null));
        Assert.Equal(NasDecision.ChangedElsewhere, NasComparer.ByContent(Hash, OtherHash, null));
    }
}
