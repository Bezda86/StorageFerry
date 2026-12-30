// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using System.Text.RegularExpressions;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Localization;

/// <summary>
/// Checks the English texts in Strings.resx (the source) and their translations in Strings.de.resx
/// and Strings.cs.resx, as compiled into the main and the satellite assemblies.
/// </summary>
public sealed partial class StringsTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("cs")]
    public void EveryKeyHasTextInLanguage(string language)
    {
        var texts = ResourceTexts.Read(language);

        var withoutText = ResourceTexts.Read("en").Keys
            .Where(key => string.IsNullOrWhiteSpace(texts.GetValueOrDefault(key)))
            .ToList();

        Assert.Empty(withoutText);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("cs")]
    public void TranslationHasNoKeysMissingInEnglish(string language)
    {
        var extra = ResourceTexts.Read(language).Keys.Except(ResourceTexts.Read("en").Keys).ToList();

        Assert.Empty(extra);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("cs")]
    public void TranslationHasSamePlaceholdersAsEnglish(string language)
    {
        var texts = ResourceTexts.Read(language);

        var different = ResourceTexts.Read("en")
            .Where(english => texts.TryGetValue(english.Key, out var translation)
                && !Placeholders(english.Value).SetEquals(Placeholders(translation)))
            .Select(english => english.Key)
            .ToList();

        Assert.Empty(different);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("cs")]
    public void TextsAreValidFormatStrings(string language)
    {
        var invalid = ResourceTexts.Read(language)
            .Where(text => !IsValidFormat(text.Value))
            .Select(text => text.Key)
            .ToList();

        Assert.Empty(invalid);
    }

    /// <summary>The German texts say "das NAS" everywhere (docs/slovnicek.md; unified in M4).</summary>
    [Fact]
    public void GermanTextsSayDasNas()
    {
        var masculine = ResourceTexts.Read("de")
            .Where(text => Regex.IsMatch(text.Value, @"\b([Dd]er|[Dd]en|[Ee]inen) NAS\b"))
            .Select(text => text.Key)
            .ToList();

        Assert.Empty(masculine);
    }

    [Fact]
    public void KeysHaveAreaPrefixAndPascalCaseParts()
    {
        var invalid = ResourceTexts.Read("en").Keys.Where(key => !KeyPattern().IsMatch(key)).ToList();

        Assert.Empty(invalid);
    }

    [Theory]
    [InlineData("Main_CheckServer")]
    [InlineData("Status_ChangedOnServer")]
    [InlineData("Settings_ArchiveFolder_Hint")]
    [InlineData("Log_Downloaded")]
    [InlineData("App_Name")]
    [InlineData("WhatsNew_Title")]
    [InlineData("WhatsNew_1_0_1")]
    public void KeyPatternAcceptsKeysOfConventions(string key) => Assert.Matches(KeyPattern(), key);

    [Theory]
    [InlineData("CheckServer")]
    [InlineData("main_CheckServer")]
    [InlineData("Main_checkServer")]
    [InlineData("Main__CheckServer")]
    [InlineData("Main_CheckServer_")]
    [InlineData("Main_Check Server")]
    [InlineData("Main-CheckServer")]
    [InlineData("Main_1_0_1")]
    [InlineData("WhatsNew_1_0")]
    public void KeyPatternRejectsOtherKeys(string key) => Assert.DoesNotMatch(KeyPattern(), key);

    [Fact]
    public void GeneratedClassHasPropertyForEveryKey()
    {
        var keys = ResourceTexts.Read("en").Keys.Order(StringComparer.Ordinal);
        var properties = ResourceTexts.GeneratedProperties().Select(property => property.Name).Order(StringComparer.Ordinal);

        Assert.Equal(keys, properties);
    }

    [Theory]
    [InlineData("Version {0} ({1})", new[] { "{0}", "{1}" })]
    [InlineData("{1} – {0:HH:mm} {2,5}", new[] { "{0:HH:mm}", "{1}", "{2,5}" })]
    [InlineData("Braces {{0}} are text", new string[0])]
    [InlineData("No placeholder", new string[0])]
    public void PlaceholdersAreFoundInText(string text, string[] expected) =>
        Assert.Equal(expected.Order(StringComparer.Ordinal), Placeholders(text).Order(StringComparer.Ordinal));

    /// <summary>Placeholders such as {0}, {1:HH:mm} or {2,5}; escaped braces {{ and }} are plain text.</summary>
    private static HashSet<string> Placeholders(string text)
    {
        var withoutEscapes = text.Replace("{{", string.Empty).Replace("}}", string.Empty);
        return [.. FormatPlaceholders.Pattern().Matches(withoutEscapes).Select(match => match.Value)];
    }

    private static bool IsValidFormat(string text)
    {
        var arguments = Enumerable.Range(0, 10).Select(index => (object)$"<{index}>").ToArray();
        try
        {
            _ = string.Format(CultureInfo.InvariantCulture, text, arguments);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Area prefix and one or more parts, each in PascalCase: Main_CheckServer, Settings_ArchiveFolder_Hint. The changes of a
    /// version have its number: WhatsNew_1_0_1.
    /// </summary>
    [GeneratedRegex("^([A-Z][A-Za-z0-9]*(_[A-Z][A-Za-z0-9]*)+|WhatsNew(_[0-9]+){3})$")]
    private static partial Regex KeyPattern();
}
