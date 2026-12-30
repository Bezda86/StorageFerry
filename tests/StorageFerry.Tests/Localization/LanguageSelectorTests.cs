// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Localization;

namespace StorageFerry.Tests.Localization;

public sealed class LanguageSelectorTests
{
    [Theory]
    // Without parameter: the saved language, without it English.
    [InlineData(new string[0], null, "en")]
    [InlineData(new string[0], "de", "de")]
    [InlineData(new string[0], "cs", "cs")]
    [InlineData(new string[0], "fr", "en")]
    // The parameter wins over the saved language.
    [InlineData(new[] { "--lang", "de" }, null, "de")]
    [InlineData(new[] { "--lang", "cs" }, "de", "cs")]
    [InlineData(new[] { "--lang", "en" }, "cs", "en")]
    [InlineData(new[] { "--lang=cs" }, null, "cs")]
    [InlineData(new[] { "--LANG", "DE" }, null, "de")]
    // An unknown or missing value is ignored as if the parameter was not given.
    [InlineData(new[] { "--lang", "xx" }, "cs", "cs")]
    [InlineData(new[] { "--lang", "xx" }, null, "en")]
    [InlineData(new[] { "--lang" }, "de", "de")]
    [InlineData(new[] { "--lang=" }, null, "en")]
    // More parameters: the last one with a known value wins.
    [InlineData(new[] { "--lang", "de", "--lang", "cs" }, null, "cs")]
    [InlineData(new[] { "--lang", "de", "--lang", "xx" }, null, "de")]
    // Other arguments do not matter.
    [InlineData(new[] { "--other", "value" }, "cs", "cs")]
    [InlineData(new[] { "--language", "de" }, null, "en")]
    public void ResolveChoosesLanguage(string[] args, string? savedCode, string expected) =>
        Assert.Equal(expected, LanguageSelector.Resolve(args, savedCode).Code);
}
