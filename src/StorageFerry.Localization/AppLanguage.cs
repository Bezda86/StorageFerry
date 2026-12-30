// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;

namespace StorageFerry.Localization;

/// <summary>
/// Language of the user interface – English (the default), German or Czech – with the culture
/// used for its texts and for the formats of dates, times and numbers.
/// </summary>
public sealed class AppLanguage
{
    private AppLanguage(string code, string cultureName)
    {
        Code = code;
        Culture = CultureInfo.GetCultureInfo(cultureName);
    }

    /// <summary>English; dates and numbers as in the United Kingdom (en-GB).</summary>
    public static AppLanguage English { get; } = new("en", "en-GB");

    /// <summary>German (de-DE).</summary>
    public static AppLanguage German { get; } = new("de", "de-DE");

    /// <summary>Czech (cs-CZ).</summary>
    public static AppLanguage Czech { get; } = new("cs", "cs-CZ");

    /// <summary>Language used when none is chosen: English, whatever the language of Windows is.</summary>
    public static AppLanguage Default => English;

    /// <summary>All languages of the user interface in the order in which they are offered.</summary>
    public static IReadOnlyList<AppLanguage> All { get; } = [English, German, Czech];

    /// <summary>Two-letter code used in the settings and in the parameter --lang: en, de, cs.</summary>
    public string Code { get; }

    /// <summary>
    /// Culture for the texts and for the formats of dates, times and numbers (en-GB, de-DE, cs-CZ).
    /// It ignores changes of the regional settings made by the user in Windows, so the formats are always the same.
    /// </summary>
    public CultureInfo Culture { get; }

    /// <summary>Finds the language by its code (case and surrounding spaces do not matter); null when it is unknown.</summary>
    public static AppLanguage? FromCode(string? code) =>
        string.IsNullOrWhiteSpace(code)
            ? null
            : All.FirstOrDefault(language => string.Equals(language.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));

    public override string ToString() => Code;
}
