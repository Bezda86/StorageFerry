// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.Tests.ViewModels;

/// <summary>The errors nobody expected on the thread of the window: all of them in log.txt, one message box at a time.</summary>
public sealed class UnexpectedErrorsTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly List<LogEntry> _inWindow = [];
    private readonly AppLog _log;

    public UnexpectedErrorsTests()
    {
        _log = new AppLog(LogPath);
        _log.EntryAdded += (_, entry) => _inWindow.Add(entry);
    }

    private string LogPath => Path.Combine(_ws.AppData, "log.txt");

    public void Dispose() => _ws.Dispose();

    [Fact]
    public void Error_IsInTheFileBeforeItIsShown()
    {
        var shown = new List<string>();
        var errors = new UnexpectedErrors(message =>
        {
            Assert.Contains("System.InvalidOperationException: první", Assert.Single(File.ReadAllLines(LogPath)), StringComparison.Ordinal);
            shown.Add(message);
        });

        errors.Report(_log, new InvalidOperationException("první"));

        Assert.Equal([TextFormat.Format(Strings.App_UnexpectedError, "první")], shown);
        Assert.Empty(_inWindow);
    }

    /// <summary>The window works on while the message box is open, so other errors may come: they go only to log.txt.</summary>
    [Fact]
    public void ErrorsWhileTheMessageIsOpen_AreOnlyInTheFile()
    {
        var shown = new List<string>();
        UnexpectedErrors? errors = null;
        errors = new UnexpectedErrors(message =>
        {
            shown.Add(message);
            if (shown.Count > 1)
                return;
            errors!.Report(_log, new InvalidOperationException("druhá"));
            errors.Report(_log, new InvalidOperationException("třetí"));
        });

        errors.Report(_log, new InvalidOperationException("první"));

        Assert.Equal([TextFormat.Format(Strings.App_UnexpectedError, "první")], shown);
        Assert.Collection(
            File.ReadAllLines(LogPath),
            line => Assert.Contains("System.InvalidOperationException: první", line, StringComparison.Ordinal),
            line => Assert.Contains("System.InvalidOperationException: druhá", line, StringComparison.Ordinal),
            line => Assert.Contains("System.InvalidOperationException: třetí", line, StringComparison.Ordinal));
        Assert.Empty(_inWindow);
    }

    /// <summary>After the message is closed the next error is shown again, also when showing the last one failed.</summary>
    [Fact]
    public void ErrorAfterTheMessageWasClosed_IsShownAgain()
    {
        var shown = new List<string>();
        var errors = new UnexpectedErrors(message =>
        {
            shown.Add(message);
            if (shown.Count == 2)
                throw new NotSupportedException();
        });

        errors.Report(_log, new InvalidOperationException("první"));
        Assert.Throws<NotSupportedException>(() => errors.Report(_log, new InvalidOperationException("druhá")));
        errors.Report(_log, new InvalidOperationException("třetí"));

        Assert.Equal(3, shown.Count);
        Assert.Equal(TextFormat.Format(Strings.App_UnexpectedError, "třetí"), shown[^1]);
    }

    /// <summary>Before the application has its log – an error of the start – the message box is still shown.</summary>
    [Fact]
    public void WithoutALog_TheErrorIsShown()
    {
        var shown = new List<string>();

        new UnexpectedErrors(shown.Add).Report(null, new InvalidOperationException("první"));

        Assert.Equal([TextFormat.Format(Strings.App_UnexpectedError, "první")], shown);
    }
}
