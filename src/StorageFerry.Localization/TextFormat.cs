// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;

namespace StorageFerry.Localization;

/// <summary>Fills the placeholders {0}, {1} … of a text from <see cref="Strings"/> in the language of the application.</summary>
public static class TextFormat
{
    /// <summary>
    /// Formats the text with the current culture, so dates and numbers in it follow the language of the application
    /// (en-GB, de-DE, cs-CZ).
    /// </summary>
    public static string Format(string text, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, text, arguments);
}
