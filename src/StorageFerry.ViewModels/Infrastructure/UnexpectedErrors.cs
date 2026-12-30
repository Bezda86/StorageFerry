// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;
using StorageFerry.Localization;

namespace StorageFerry.ViewModels.Infrastructure;

/// <summary>
/// The errors nobody expected on the thread of the window (docs/bezpecnost.md, finding 10): each goes to log.txt with its
/// type and call stack before anything is shown, and only one message box is open at a time. While it is open the window
/// works on, so an error that comes again and again would otherwise cover the screen with them.
/// </summary>
/// <param name="show">Shows the message and returns when the user has closed it.</param>
public sealed class UnexpectedErrors(Action<string> show)
{
    private bool _isShown;

    /// <summary>Only on the thread of the window; <paramref name="log"/> is null until the application has one.</summary>
    public void Report(AppLog? log, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        log?.Unexpected(error, inWindow: false);
        if (_isShown)
            return;

        _isShown = true;
        try
        {
            show(TextFormat.Format(Strings.App_UnexpectedError, error.Message));
        }
        finally
        {
            _isShown = false;
        }
    }
}
