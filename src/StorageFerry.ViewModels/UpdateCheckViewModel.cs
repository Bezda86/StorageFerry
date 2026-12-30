// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// The block Updates of the window Settings (docs/rozbor_m5.md, 6.2): Check now with its result, or why the application
/// cannot be updated here – then the block is inactive. The check itself does the main window, which also shows the new
/// version there.
/// </summary>
public sealed class UpdateCheckViewModel : ViewModelBase
{
    private string _text;
    private bool _isProblem;

    /// <param name="unavailableReason">Why the application cannot be updated; null when it can.</param>
    /// <param name="check">Looks for a new version; returns the text of the result and whether the check failed.</param>
    public UpdateCheckViewModel(string? unavailableReason, Func<Task<(string Text, bool IsProblem)>> check)
    {
        ArgumentNullException.ThrowIfNull(check);

        IsAvailable = unavailableReason is null;
        _text = unavailableReason ?? string.Empty;
        CheckNowCommand = new AsyncRelayCommand(
            async () =>
            {
                (Text, IsProblem) = (Strings.Main_Busy_CheckingUpdate, false);
                (Text, IsProblem) = await check();
            },
            () => IsAvailable);
    }

    public bool IsAvailable { get; }

    /// <summary>Next to the button: the result of the last check, or why the block is inactive.</summary>
    public string Text
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    /// <summary>The check failed: the text is red.</summary>
    public bool IsProblem
    {
        get => _isProblem;
        private set => SetProperty(ref _isProblem, value);
    }

    public AsyncRelayCommand CheckNowCommand { get; }
}
