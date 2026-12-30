// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Localization;

namespace StorageFerry.Tests.Localization;

public sealed class AppLanguageTests
{
    [Fact]
    public void LanguagesAreEnglishGermanAndCzech() =>
        Assert.Equal(new[] { "en", "de", "cs" }, AppLanguage.All.Select(language => language.Code));

    [Fact]
    public void DefaultLanguageIsEnglish() => Assert.Same(AppLanguage.English, AppLanguage.Default);

    [Theory]
    [InlineData("en", "en-GB")]
    [InlineData("de", "de-DE")]
    [InlineData("cs", "cs-CZ")]
    public void LanguageHasCultureForTextsAndFormats(string code, string cultureName)
    {
        var language = AppLanguage.FromCode(code);

        Assert.NotNull(language);
        Assert.Equal(cultureName, language.Culture.Name);
        Assert.False(language.Culture.UseUserOverride);
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("EN", "en")]
    [InlineData(" de ", "de")]
    [InlineData("Cs", "cs")]
    public void FromCodeIgnoresCaseAndSpaces(string code, string expected) =>
        Assert.Equal(expected, AppLanguage.FromCode(code)?.Code);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("fr")]
    [InlineData("en-GB")]
    [InlineData("english")]
    public void FromCodeReturnsNullForUnknownCode(string? code) => Assert.Null(AppLanguage.FromCode(code));
}
