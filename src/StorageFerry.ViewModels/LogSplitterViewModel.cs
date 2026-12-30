// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// The splitter above the log in the main window (design/vzhled.md, LogSplitter): the height of the log and its limits.
/// The list of the files and the log share the free height of the window: the log has the height the user set, the list
/// gets the rest. When the list would get lower than its smallest height, the log gives way down to its own smallest
/// height, and in a higher window it returns to the height the user set. The window only reports its free height and the
/// movement of the mouse and shows <see cref="LogHeight"/>. All heights are in the units of WPF (1/96 inch).
/// </summary>
public sealed class LogSplitterViewModel : ViewModelBase
{
    /// <summary>Height of the log until the user sets another one, and again after a double-click on the splitter.</summary>
    public const double DefaultLogHeight = 190;

    /// <summary>Smallest height of the log.</summary>
    public const double MinLogHeight = 100;

    /// <summary>Smallest height of the list (the block ServerSection): the toolbar, the header and 3 rows.</summary>
    public const double MinListHeight = 230;

    private double? _userHeight;
    private double _freeHeight = double.PositiveInfinity;
    private double _logHeight = DefaultLogHeight;

    /// <summary>The splitter was let go or double-clicked: <see cref="UserHeight"/> is to be saved.</summary>
    public event EventHandler? HeightSet;

    /// <summary>
    /// Height of the log the user set, null = none, <see cref="DefaultLogHeight"/> applies. It is saved in state.json and
    /// does not change with the window, so a log that had to give way returns to it.
    /// </summary>
    public double? UserHeight
    {
        get => _userHeight;
        set
        {
            if (SetProperty(ref _userHeight, value))
                UpdateLogHeight();
        }
    }

    /// <summary>Height of the window that the list and the log share; not limited until the window reports it.</summary>
    public double FreeHeight
    {
        get => _freeHeight;
        set
        {
            if (SetProperty(ref _freeHeight, value))
                UpdateLogHeight();
        }
    }

    /// <summary>Height of the log in the window (the block LogSection).</summary>
    public double LogHeight
    {
        get => _logHeight;
        private set => SetProperty(ref _logHeight, value);
    }

    /// <summary>The list keeps its smallest height; when there is no room for both, the log still has its own.</summary>
    private double MaxLogHeight => Math.Max(MinLogHeight, FreeHeight - MinListHeight);

    /// <summary>
    /// The mouse moved the splitter from its place: down (positive) makes the log lower, up higher, at most to the limits.
    /// Whole numbers are kept, so state.json stays readable.
    /// </summary>
    public void Drag(double verticalChange)
    {
        var height = Math.Clamp(LogHeight - verticalChange, MinLogHeight, MaxLogHeight);

        // Pulled against a limit, nothing moves: a log that gave way in a low window keeps the height set for a higher one.
        if (height != LogHeight)
            UserHeight = Math.Round(height);
    }

    /// <summary>The mouse let the splitter go.</summary>
    public void EndDrag() => HeightSet?.Invoke(this, EventArgs.Empty);

    /// <summary>A double-click on the splitter: the log gets its default height again.</summary>
    public void Reset()
    {
        UserHeight = null;
        HeightSet?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateLogHeight() =>
        LogHeight = Math.Clamp(UserHeight ?? DefaultLogHeight, MinLogHeight, MaxLogHeight);
}
