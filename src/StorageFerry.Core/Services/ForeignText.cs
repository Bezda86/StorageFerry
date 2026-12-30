// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Services;

/// <summary>
/// Short texts that somebody else wrote – the Subject of a document, the user and the computer of a lock, an invalid name
/// of a file – before they get to the window and to the log (docs/bezpecnost.md, findings 2, 5 and 6).
/// </summary>
internal static class ForeignText
{
    /// <summary>
    /// The text without control characters (line breaks among them) and without the characters that change the direction
    /// of writing, trimmed and shortened; null when nothing is left.
    /// </summary>
    public static string? Clean(string? text, int length)
    {
        if (text is null)
            return null;

        var clean = string.Concat(text.Where(character => !IsControl(character) && !ChangesDirection(character))).Trim();
        return clean.Length == 0 ? null : Shorten(clean, length);
    }

    /// <summary>At most <paramref name="length"/> characters of the text; a character of two parts (a surrogate pair) is never split.</summary>
    public static string Shorten(string text, int length)
    {
        if (text.Length <= length)
            return text;

        return text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    }

    /// <summary>The control characters and the two separators of lines and paragraphs of Unicode, which are none of them.</summary>
    private static bool IsControl(char character) => char.IsControl(character) || character is '\u2028' or '\u2029';

    /// <summary>The characters that change the direction of writing, the three marks among them: with them a text looks like another one.</summary>
    private static bool ChangesDirection(char character) =>
        character is '\u061C' or '\u200E' or '\u200F' || TransferRules.ChangesDirection(character);
}
