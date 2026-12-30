// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// The splitter above the log (docs/plan.md, M3c): the limits of the height of the log, the log that gives way in a low
/// window and returns in a higher one, and the double-click. Saving to state.json is in MainViewModelLogHeightTests.
/// </summary>
public sealed class LogSplitterViewModelTests
{
    /// <summary>A window in which the list and the log share the given height.</summary>
    private static LogSplitterViewModel Splitter(double freeHeight, double? userHeight = null) =>
        new() { FreeHeight = freeHeight, UserHeight = userHeight };

    private static double ListHeight(LogSplitterViewModel splitter) => splitter.FreeHeight - splitter.LogHeight;

    [Fact]
    public void WithoutASetHeight_TheLogHas190()
    {
        Assert.Equal(190, new LogSplitterViewModel().LogHeight);
        Assert.Equal(190, Splitter(freeHeight: 600).LogHeight);
        Assert.Null(Splitter(freeHeight: 600).UserHeight);
    }

    [Theory]
    [InlineData(null, 190)]
    [InlineData(300.0, 300)]
    public void WhenTheWindowChanges_TheLogKeepsItsHeightAndTheListGetsTheRest(double? userHeight, double expected)
    {
        var splitter = Splitter(freeHeight: 600, userHeight);

        foreach (var freeHeight in new[] { 600.0, 900, 530, 2000, 545.5 })
        {
            splitter.FreeHeight = freeHeight;

            Assert.Equal(expected, splitter.LogHeight);
            Assert.Equal(freeHeight - expected, ListHeight(splitter));
        }
    }

    /// <summary>First the list shrinks to 230, then the log gives way down to 100; a higher window gives the height back.</summary>
    [Theory]
    [InlineData(null, 190)]
    [InlineData(300.0, 300)]
    public void InALowWindow_TheLogGivesWayAndReturns(double? userHeight, double expected)
    {
        var splitter = Splitter(freeHeight: 600, userHeight);

        splitter.FreeHeight = 230 + expected;
        Assert.Equal(expected, splitter.LogHeight);

        splitter.FreeHeight = 381.5;
        Assert.Equal(151.5, splitter.LogHeight);
        Assert.Equal(230, ListHeight(splitter));

        splitter.FreeHeight = 330;
        Assert.Equal(100, splitter.LogHeight);
        Assert.Equal(230, ListHeight(splitter));

        Assert.Equal(userHeight, splitter.UserHeight);
        splitter.FreeHeight = 600;
        Assert.Equal(expected, splitter.LogHeight);
    }

    /// <summary>No room for both smallest heights (or a minimized window): the log keeps its own, the list gets what is left.</summary>
    [Theory]
    [InlineData(329.0)]
    [InlineData(150.0)]
    [InlineData(0.0)]
    [InlineData(-40.0)]
    public void TheLogIsNeverLowerThan100(double freeHeight)
    {
        var splitter = Splitter(freeHeight);

        Assert.Equal(100, splitter.LogHeight);

        splitter.Drag(50);
        Assert.Equal(100, splitter.LogHeight);
        splitter.Drag(-50);
        Assert.Equal(100, splitter.LogHeight);

        splitter.FreeHeight = 600;
        Assert.Equal(190, splitter.LogHeight);
    }

    [Fact]
    public void Drag_UpMakesTheLogHigherAndDownLower()
    {
        var splitter = Splitter(freeHeight: 600);

        splitter.Drag(-40);
        Assert.Equal(230, splitter.LogHeight);
        Assert.Equal(370, ListHeight(splitter));

        splitter.Drag(-10);
        splitter.Drag(75);
        Assert.Equal(165, splitter.LogHeight);
        Assert.Equal(165, splitter.UserHeight);
        Assert.Equal(435, ListHeight(splitter));
    }

    [Fact]
    public void Drag_StopsAtTheLimits()
    {
        var splitter = Splitter(freeHeight: 600);

        splitter.Drag(-1000);
        Assert.Equal(370, splitter.LogHeight);
        Assert.Equal(230, ListHeight(splitter));

        splitter.Drag(1000);
        Assert.Equal(100, splitter.LogHeight);
        Assert.Equal(500, ListHeight(splitter));
        Assert.Equal(100, splitter.UserHeight);
    }

    /// <summary>The free height is in pixels of the screen, at 150 % thirds; the list still keeps its 230 at the limit.</summary>
    [Fact]
    public void Drag_SetsWholeNumbersAndKeepsTheListAtTheLimit()
    {
        var splitter = Splitter(freeHeight: 572 + 2.0 / 3);

        splitter.Drag(-2.0 / 3);
        Assert.Equal(191, splitter.UserHeight);

        splitter.Drag(-1000);
        Assert.Equal(343, splitter.UserHeight);
        Assert.Equal(342 + 2.0 / 3, splitter.LogHeight, tolerance: 1e-9);
        Assert.Equal(230, ListHeight(splitter), tolerance: 1e-9);
    }

    /// <summary>In a low window the drag starts from the height the user sees, not from the set one.</summary>
    [Fact]
    public void Drag_InALowWindow_StartsFromTheShownHeight()
    {
        var splitter = Splitter(freeHeight: 380, userHeight: 300);
        Assert.Equal(150, splitter.LogHeight);

        splitter.Drag(20);

        Assert.Equal(130, splitter.LogHeight);
        splitter.FreeHeight = 800;
        Assert.Equal(130, splitter.LogHeight);
    }

    /// <summary>The log cannot be higher in this window, so nothing moves and the set height stays for a higher window.</summary>
    [Fact]
    public void Drag_AgainstTheLimit_KeepsTheSetHeight()
    {
        var splitter = Splitter(freeHeight: 380, userHeight: 300);

        splitter.Drag(-30);
        Assert.Equal(150, splitter.LogHeight);
        Assert.Equal(300, splitter.UserHeight);

        splitter.FreeHeight = 800;
        Assert.Equal(300, splitter.LogHeight);
    }

    [Fact]
    public void Reset_GivesTheDefaultHeight()
    {
        var splitter = Splitter(freeHeight: 600, userHeight: 320);

        splitter.Reset();

        Assert.Equal(190, splitter.LogHeight);
        Assert.Null(splitter.UserHeight);
    }

    [Fact]
    public void Reset_InALowWindow_GivesTheDefaultHeightAfterItGrows()
    {
        var splitter = Splitter(freeHeight: 380, userHeight: 120);

        splitter.Reset();
        Assert.Equal(150, splitter.LogHeight);

        splitter.FreeHeight = 600;
        Assert.Equal(190, splitter.LogHeight);
    }

    /// <summary>Values of a hand-edited state.json are shown within the limits.</summary>
    [Theory]
    [InlineData(0.0, 100)]
    [InlineData(-25.0, 100)]
    [InlineData(99.0, 100)]
    [InlineData(100000.0, 370)]
    public void SetHeightOutsideTheLimits_IsShownWithinThem(double userHeight, double expected)
    {
        Assert.Equal(expected, Splitter(freeHeight: 600, userHeight).LogHeight);
    }

    /// <summary>The height is to be saved when the splitter is let go and after a double-click, never while it moves.</summary>
    [Fact]
    public void HeightSet_ComesAfterTheDragAndAfterTheDoubleClick()
    {
        var splitter = Splitter(freeHeight: 600);
        var saved = new List<double?>();
        splitter.HeightSet += (_, _) => saved.Add(splitter.UserHeight);

        splitter.Drag(-10);
        splitter.Drag(-20);
        splitter.FreeHeight = 700;
        Assert.Empty(saved);

        splitter.EndDrag();
        splitter.Reset();
        Assert.Equal(new double?[] { 220, null }, saved);
    }

    /// <summary>The window lays the blocks out again only when the height of the log really changes.</summary>
    [Fact]
    public void LogHeight_IsAnnouncedOnlyWhenItChanges()
    {
        var splitter = Splitter(freeHeight: 600);
        var announced = new List<double>();
        splitter.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LogSplitterViewModel.LogHeight))
                announced.Add(splitter.LogHeight);
        };

        splitter.FreeHeight = 800;
        splitter.FreeHeight = 450;
        Assert.Empty(announced);

        splitter.FreeHeight = 400;
        splitter.Drag(-5);
        splitter.Drag(10);
        Assert.Equal(new[] { 170.0, 160 }, announced);
    }
}
