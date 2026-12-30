// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.RegularExpressions;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

public sealed partial class AppLogTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private string LogPath => Path.Combine(_ws.AppData, "log.txt");

    [Theory]
    [InlineData(LogLevel.Info, "INFO ")]
    [InlineData(LogLevel.Success, "OK   ")]
    [InlineData(LogLevel.Warning, "WARN ")]
    [InlineData(LogLevel.Error, "ERROR")]
    public void Add_WritesLineWithTimeAndEnglishMarker(LogLevel level, string marker)
    {
        var log = new AppLog(LogPath);

        log.Add(level, "Nastavení uloženo.");

        var line = Assert.Single(File.ReadAllLines(LogPath));
        Assert.Matches(LinePattern(), line);
        Assert.EndsWith($" {marker} Nastavení uloženo.", line);
    }

    /// <summary>A name with a character that changes the direction of writing would look like another one (docs/rozbor_m4c.md, 2.2).</summary>
    [Fact]
    public void ACharacterThatChangesTheDirection_IsWrittenOut()
    {
        var log = new AppLog(LogPath);
        var received = new List<string>();
        log.EntryAdded += (_, entry) => received.Add(entry.Message);
        const string name = "Faktura\u202Efdp.exe";
        const string shown = "Faktura[U+202E]fdp.exe";

        log.Warning(name);
        log.FileOnly(LogLevel.Info, name);
        log.Unexpected(new IOException(name));

        Assert.Equal([shown, TextFormat.Format(Strings.Log_UnexpectedError, shown)], received);
        var lines = File.ReadAllLines(LogPath);
        Assert.Equal(3, lines.Length);
        Assert.All(lines, line => Assert.Contains(shown, line, StringComparison.Ordinal));
        Assert.DoesNotContain('\u202E', File.ReadAllText(LogPath));
    }

    /// <summary>
    /// A text from outside – a forged lock, the name of a file, a message of Windows – never makes a record of its own
    /// (docs/bezpecnost.md, finding 5). The window gets the text as it is.
    /// </summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    [InlineData("\f")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public void EachRecord_IsOneLine(string lineBreak)
    {
        var log = new AppLog(LogPath);
        var received = new List<string>();
        log.EntryAdded += (_, entry) => received.Add(entry.Message);
        var message = $"Otevřeno: Karel{lineBreak}2026-12-24 10:00:00 OK    Nahráno do firmy";

        log.Warning(message);
        log.FileOnly(LogLevel.Error, message);

        Assert.Equal([message], received);
        var text = File.ReadAllText(LogPath);
        Assert.Equal(2, text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(2, text.ReplaceLineEndings("\n").Count(character => character == '\n'));
        Assert.All(File.ReadAllLines(LogPath), line => Assert.EndsWith(" Otevřeno: Karel 2026-12-24 10:00:00 OK    Nahráno do firmy", line, StringComparison.Ordinal));
    }

    /// <summary>
    /// An error nobody expected (docs/bezpecnost.md, finding 10): log.txt has its type, the type of its cause and the call
    /// stack, all in one line; the window only its message, or nothing when a message box shows it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnexpectedError_HasItsTypeAndCallStackInTheFile(bool inWindow)
    {
        var log = new AppLog(LogPath);
        var received = new List<LogEntry>();
        log.EntryAdded += (_, entry) => received.Add(entry);

        log.Unexpected(Thrown(), inWindow);

        var line = Assert.Single(File.ReadAllLines(LogPath));
        Assert.Matches(LinePattern(), line);
        Assert.Contains(" ERROR " + TextFormat.Format(Strings.Log_UnexpectedError, "System.InvalidOperationException: Něco se nepovedlo."), line, StringComparison.Ordinal);
        Assert.Contains("---> System.DivideByZeroException: ", line, StringComparison.Ordinal);
        Assert.Contains($" at {typeof(AppLogTests).FullName}.{nameof(Thrown)}()", line, StringComparison.Ordinal);
        if (inWindow)
            Assert.Equal((LogLevel.Error, TextFormat.Format(Strings.Log_UnexpectedError, "Něco se nepovedlo.")), received.Select(entry => (entry.Level, entry.Message)).Single());
        else
            Assert.Empty(received);
    }

    private static InvalidOperationException Thrown()
    {
        try
        {
            throw new InvalidOperationException("Něco se nepovedlo.", new DivideByZeroException());
        }
        catch (InvalidOperationException ex)
        {
            return ex;
        }
    }

    [Fact]
    public void Add_AppendsAndWritesUtf8WithoutBom()
    {
        var log = new AppLog(LogPath);

        log.Info("první");
        log.Success("druhý");

        Assert.Equal(2, File.ReadAllLines(LogPath).Length);
        Assert.NotEqual(0xEF, File.ReadAllBytes(LogPath)[0]);
    }

    [Fact]
    public void Add_RaisesEntryAdded()
    {
        var log = new AppLog(LogPath);
        LogEntry? received = null;
        log.EntryAdded += (_, entry) => received = entry;

        log.Warning("Pozor");

        Assert.NotNull(received);
        Assert.Equal(LogLevel.Warning, received.Level);
        Assert.Equal("Pozor", received.Message);
    }

    [Fact]
    public void WithoutFile_OnlyRaisesEvent()
    {
        var log = new AppLog(null);
        var count = 0;
        log.EntryAdded += (_, _) => count++;

        log.Error("Chyba");

        Assert.Equal(1, count);
        Assert.Null(log.OldFilePath);
        Assert.Empty(Directory.GetFiles(_ws.AppData));
    }

    [Fact]
    public void LargeFile_IsMovedToOldLog()
    {
        File.WriteAllText(LogPath, new string('x', (int)AppLog.MaxFileSize + 1));
        var log = new AppLog(LogPath);

        log.Info("nový");

        Assert.Equal(Path.Combine(_ws.AppData, "log.old.txt"), log.OldFilePath);
        Assert.Equal(AppLog.MaxFileSize + 1, new FileInfo(log.OldFilePath!).Length);
        Assert.EndsWith(" nový", Assert.Single(File.ReadAllLines(LogPath)));
    }

    [Fact]
    public void MissingFolder_IsCreated()
    {
        var path = Path.Combine(_ws.Root, "new", "StorageFerry", "log.txt");

        new AppLog(path).Info("první");

        Assert.True(File.Exists(path));
    }

    [Fact]
    public void FileThatCannotBeWritten_DoesNotStopTheLog()
    {
        // The path of log.txt is a folder: writing fails, the event still comes.
        var log = new AppLog(_ws.AppData);
        var count = 0;
        log.EntryAdded += (_, _) => count++;

        log.Info("text");

        Assert.Equal(1, count);
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} (INFO |OK   |WARN |ERROR) ")]
    private static partial Regex LinePattern();
}
