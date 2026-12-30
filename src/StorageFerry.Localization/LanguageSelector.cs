// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;

namespace StorageFerry.Localization;

/// <summary>Chooses the language when the application starts and sets it for the whole application.</summary>
public static class LanguageSelector
{
    /// <summary>Command-line parameter with the language of this run: --lang en|de|cs (also --lang=de).</summary>
    public const string Parameter = "--lang";

    /// <summary>
    /// Chooses the language of this run: the parameter --lang wins over the saved language; without both
    /// it is English. An unknown value of --lang is ignored as if the parameter was not given.
    /// </summary>
    /// <param name="args">Command-line arguments without the path of the program.</param>
    /// <param name="savedCode">Code of the language saved in the settings, or null.</param>
    public static AppLanguage Resolve(IReadOnlyList<string> args, string? savedCode) =>
        FromCommandLine(args) ?? AppLanguage.FromCode(savedCode) ?? AppLanguage.Default;

    /// <summary>Language of the last parameter --lang with a known value; null when there is none.</summary>
    public static AppLanguage? FromCommandLine(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        AppLanguage? result = null;
        for (var i = 0; i < args.Count; i++)
        {
            string? value = null;
            if (string.Equals(args[i], Parameter, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Count)
                    value = args[++i];
            }
            else if (args[i].StartsWith(Parameter + "=", StringComparison.OrdinalIgnoreCase))
            {
                value = args[i][(Parameter.Length + 1)..];
            }

            result = AppLanguage.FromCode(value) ?? result;
        }

        return result;
    }

    /// <summary>
    /// Sets the language of the texts (UI culture) and of the formats of dates, times and numbers (culture),
    /// on the current thread and as the default for all threads started later.
    /// </summary>
    public static void Apply(AppLanguage language)
    {
        ArgumentNullException.ThrowIfNull(language);

        CultureInfo.DefaultThreadCurrentCulture = language.Culture;
        CultureInfo.DefaultThreadCurrentUICulture = language.Culture;
        CultureInfo.CurrentCulture = language.Culture;
        CultureInfo.CurrentUICulture = language.Culture;
    }
}
