// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using System.Text;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>Level of an entry of the log; the main window shows it as ·, ✓, ! or ✗.</summary>
public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message);

/// <summary>
/// Log of events: sends each entry to the main window (event <see cref="EntryAdded"/>) and appends it to log.txt.
/// The text is in the language the application runs in; the marker of the level in log.txt is always English
/// (INFO, OK, WARN, ERROR), so the file can be searched the same way in every language. Each entry is one line there: a
/// line break in a text from outside would make a record that StorageFerry never wrote (docs/bezpecnost.md, finding 5).
/// The characters that change the direction of writing are written out here and in the window (<see cref="TransferRules.Visible"/>):
/// a name with one of them would look like another name. Entries may come from any thread.
/// </summary>
public sealed class AppLog
{
    /// <summary>Above this size log.txt is moved to log.old.txt and a new one starts.</summary>
    public const long MaxFileSize = 1_000_000;

    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string? _filePath;
    private readonly Lock _sync = new();

    /// <param name="filePath">Path of log.txt; null writes no file (tests).</param>
    public AppLog(string? filePath)
    {
        _filePath = filePath;
        if (_filePath is null)
            return;

        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without the folder only the file is not written; the log in the window works.
        }
    }

    public event EventHandler<LogEntry>? EntryAdded;

    /// <summary>Path of the previous log, where log.txt goes when it grows over <see cref="MaxFileSize"/>.</summary>
    public string? OldFilePath => _filePath is null ? null : Path.ChangeExtension(_filePath, ".old.txt");

    public void Info(string message) => Add(LogLevel.Info, message);

    public void Success(string message) => Add(LogLevel.Success, message);

    public void Warning(string message) => Add(LogLevel.Warning, message);

    public void Error(string message) => Add(LogLevel.Error, message);

    public void Add(LogLevel level, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, TransferRules.Visible(message));
        WriteToFile(entry);
        EntryAdded?.Invoke(this, entry);
    }

    /// <summary>
    /// An entry only for log.txt, not for the window (docs/rozbor_m3b.md, 10): each file of a managed folder and the
    /// problems over the limit of the window – the log in the window keeps one summary per folder.
    /// </summary>
    public void FileOnly(LogLevel level, string message) => WriteToFile(new LogEntry(DateTime.Now, level, TransferRules.Visible(message)));

    /// <summary>
    /// An error nobody expected (docs/bezpecnost.md, finding 10): log.txt gets its type and call stack too, otherwise its
    /// cause can hardly be found later; the window only what happened.
    /// </summary>
    /// <param name="inWindow">False when a message box shows the error: an error of the log in the window must not come back to it.</param>
    public void Unexpected(Exception error, bool inWindow = true)
    {
        ArgumentNullException.ThrowIfNull(error);

        var now = DateTime.Now;
        WriteToFile(new LogEntry(now, LogLevel.Error, TransferRules.Visible(TextFormat.Format(Strings.Log_UnexpectedError, error))));
        if (inWindow)
            EntryAdded?.Invoke(this, new LogEntry(now, LogLevel.Error, TransferRules.Visible(TextFormat.Format(Strings.Log_UnexpectedError, error.Message))));
    }

    private void WriteToFile(LogEntry entry)
    {
        if (_filePath is null)
            return;

        var marker = entry.Level switch
        {
            LogLevel.Success => "OK   ",
            LogLevel.Warning => "WARN ",
            LogLevel.Error => "ERROR",
            _ => "INFO ",
        };
        var line = string.Create(CultureInfo.InvariantCulture, $"{entry.Time:yyyy-MM-dd HH:mm:ss} {marker} {entry.Message.ReplaceLineEndings(" ")}{Environment.NewLine}");

        try
        {
            lock (_sync)
            {
                var info = new FileInfo(_filePath);
                if (info.Exists && info.Length > MaxFileSize)
                    File.Move(_filePath, OldFilePath!, overwrite: true);

                File.AppendAllText(_filePath, line, Utf8WithoutBom);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Writing log.txt is not critical; the log in the window works on.
        }
    }
}
