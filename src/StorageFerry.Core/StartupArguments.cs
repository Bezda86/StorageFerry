// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Localization;

namespace StorageFerry.Core;

/// <summary>
/// Parameters of the command line besides --lang (<see cref="LanguageSelector"/>): --data with a folder for the data
/// of the application instead of %APPDATA%\StorageFerry (for trials) and --restart of an instance started by a restart.
/// </summary>
public static class StartupArguments
{
    /// <summary>Folder for settings.json, state.json and log.txt: --data D:\Folder (also --data=D:\Folder).</summary>
    public const string DataParameter = "--data";

    /// <summary>The instance was started by a restart and waits until the old one ends.</summary>
    public const string RestartParameter = "--restart";

    public static bool IsRestart(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Any(arg => string.Equals(arg, RestartParameter, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Folder of the last parameter --data with environment variables expanded (%LOCALAPPDATA%\StorageFerry-test);
    /// null when the parameter is not given, an empty text when it has no value. Check it with <see cref="IsValidDataFolder"/>.
    /// </summary>
    public static string? DataFolder(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        string? value = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (string.Equals(args[i], DataParameter, StringComparison.OrdinalIgnoreCase))
                value = i + 1 < args.Count ? args[++i] : string.Empty;
            else if (args[i].StartsWith(DataParameter + "=", StringComparison.OrdinalIgnoreCase))
                value = args[i][(DataParameter.Length + 1)..];
        }

        return value is null ? null : Environment.ExpandEnvironmentVariables(value.Trim());
    }

    /// <summary>
    /// Only a full path is accepted: a relative one would depend on the folder the application was started from.
    /// The application then ends with a message rather than use %APPDATA%\StorageFerry instead.
    /// </summary>
    public static bool IsValidDataFolder(string folder) =>
        !string.IsNullOrWhiteSpace(folder) && Path.IsPathFullyQualified(folder);

    /// <summary>
    /// Arguments of the new instance after a restart: the same ones (--data stays) without --lang, so the language
    /// just chosen in the settings applies, and with one --restart.
    /// </summary>
    public static IReadOnlyList<string> ForRestart(IReadOnlyList<string> args) => WithRestart(args, keepLanguage: false);

    /// <summary>
    /// Arguments of the new version after an update: all of them, also --lang – the user changed nothing –, and one
    /// --restart (docs/rozbor_m5.md, 5.2).
    /// </summary>
    public static IReadOnlyList<string> ForUpdate(IReadOnlyList<string> args) => WithRestart(args, keepLanguage: true);

    private static List<string> WithRestart(IReadOnlyList<string> args, bool keepLanguage)
    {
        ArgumentNullException.ThrowIfNull(args);

        var result = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var isLanguage = string.Equals(arg, LanguageSelector.Parameter, StringComparison.OrdinalIgnoreCase);
            if (isLanguage && !keepLanguage)
            {
                i++; // its value
                continue;
            }

            if ((!keepLanguage && arg.StartsWith(LanguageSelector.Parameter + "=", StringComparison.OrdinalIgnoreCase))
                || string.Equals(arg, RestartParameter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(arg);
            if ((isLanguage || string.Equals(arg, DataParameter, StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Count)
                result.Add(args[++i]); // the language or the folder, whatever it looks like
        }

        result.Add(RestartParameter);
        return result;
    }
}
