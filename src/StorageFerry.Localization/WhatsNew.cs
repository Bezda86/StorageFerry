// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;

namespace StorageFerry.Localization;

/// <summary>What a version of the application brought, in the language of the application.</summary>
/// <param name="Changes">One line for each change.</param>
public sealed record VersionNews(Version Version, IReadOnlyList<string> Changes);

/// <summary>
/// The texts of the window What's new (docs/rozbor_m5.md, 6.3): the key WhatsNew_1_0_1 has the changes of version 1.0.1,
/// one on each line. A version without a text is left out; the release script does not release such a version.
/// </summary>
public static partial class WhatsNew
{
    /// <summary>The changes after the version <paramref name="last"/> up to and including <paramref name="running"/>, the newest version first.</summary>
    public static IReadOnlyList<VersionNews> Since(Version last, Version running) =>
        Since(
            last,
            running,
            Strings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: true)!.Cast<DictionaryEntry>().Select(text => (string)text.Key),
            key => Strings.ResourceManager.GetString(key, Strings.Culture));

    /// <summary>The same with the texts given by the caller, for the tests.</summary>
    internal static IReadOnlyList<VersionNews> Since(Version last, Version running, IEnumerable<string> keys, Func<string, string?> textOf) =>
        keys
            .Select(key => (Key: key, Match: KeyPattern().Match(key)))
            .Where(item => item.Match.Success)
            .Select(item => (item.Key, Version: Version.Parse(item.Match.Groups[1].Value.Replace('_', '.'))))
            .Where(item => item.Version > last && item.Version <= running)
            .OrderByDescending(item => item.Version)
            .Select(item => new VersionNews(item.Version, (textOf(item.Key) ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
            .ToList();

    [GeneratedRegex(@"\AWhatsNew_([0-9]{1,5}_[0-9]{1,5}_[0-9]{1,5})\z")]
    private static partial Regex KeyPattern();
}
