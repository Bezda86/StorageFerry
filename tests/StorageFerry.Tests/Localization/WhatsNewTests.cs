// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Localization;

/// <summary>
/// The texts of the window What's new (docs/rozbor_m5.md, 6.3): the versions after the last one that ran, the newest first,
/// each with one change on a line.
/// </summary>
public sealed class WhatsNewTests
{
    private static readonly Dictionary<string, string?> Texts = new()
    {
        ["WhatsNew_Title"] = "Co je nového",
        ["WhatsNew_Version"] = "Co je nového ve verzi {0}",
        ["WhatsNew_1_0_0"] = "První verze",
        ["WhatsNew_1_0_1"] = "Oprava jedna\n  Oprava dvě  \r\n\n",
        ["WhatsNew_1_9_0"] = "Devátá",
        ["WhatsNew_1_10_0"] = "Desátá",
        ["WhatsNew_1_0"] = "neúplné číslo",
        ["WhatsNew_1_0_1_2"] = "dlouhé číslo",
        ["WhatsNew_1_0_x"] = "jiný klíč",
        ["Main_1_0_1"] = "jiná oblast",
    };

    private static List<string> Since(string last, string running) =>
        WhatsNew.Since(Version.Parse(last), Version.Parse(running), Texts.Keys, key => Texts[key])
            .Select(news => $"{news.Version}: {string.Join(" | ", news.Changes)}")
            .ToList();

    [Theory]
    [InlineData("1.0.0", "1.0.1", new[] { "1.0.1: Oprava jedna | Oprava dvě" })]
    [InlineData("1.0.1", "1.10.0", new[] { "1.10.0: Desátá", "1.9.0: Devátá" })]
    [InlineData("0.4.3", "1.9.0", new[] { "1.9.0: Devátá", "1.0.1: Oprava jedna | Oprava dvě", "1.0.0: První verze" })]
    [InlineData("1.9.0", "1.9.5", new string[0])]
    [InlineData("1.10.0", "1.10.0", new string[0])]
    [InlineData("1.10.0", "1.0.0", new string[0])]
    public void TheChangesSinceTheLastVersion_AreNewestFirst(string last, string running, string[] expected) =>
        Assert.Equal(expected, Since(last, running));

    /// <summary>The real texts: each version in Strings.resx has at least one change in every language.</summary>
    [Fact]
    public void EveryVersionInTheTexts_HasItsChanges()
    {
        var versions = ResourceTexts.Read("en").Keys.Count(key => key.StartsWith("WhatsNew_", StringComparison.Ordinal) && char.IsAsciiDigit(key[9]));

        var news = WhatsNew.Since(new Version(0, 0, 0), new Version(9999, 0, 0));

        Assert.Equal(versions, news.Count);
        Assert.All(news, version => Assert.NotEmpty(version.Changes));
    }
}
