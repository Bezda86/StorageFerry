// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Localization;

[Collection(CultureCollection.Name)]
public sealed class LanguageApplyTests : CultureTestBase
{
    [Theory]
    [InlineData("en", "en-GB")]
    [InlineData("de", "de-DE")]
    [InlineData("cs", "cs-CZ")]
    public void ApplySetsCultureOfTextsAndFormats(string code, string cultureName)
    {
        LanguageSelector.Apply(AppLanguage.FromCode(code)!);

        Assert.Equal(cultureName, CultureInfo.CurrentCulture.Name);
        Assert.Equal(cultureName, CultureInfo.CurrentUICulture.Name);
        Assert.Equal(cultureName, CultureInfo.DefaultThreadCurrentCulture?.Name);
        Assert.Equal(cultureName, CultureInfo.DefaultThreadCurrentUICulture?.Name);
    }

    [Fact]
    public void ThreadsStartedLaterUseTheLanguage()
    {
        LanguageSelector.Apply(AppLanguage.German);

        string? culture = null;
        string? uiCulture = null;
        var thread = new Thread(() =>
        {
            culture = CultureInfo.CurrentCulture.Name;
            uiCulture = CultureInfo.CurrentUICulture.Name;
        });
        thread.UnsafeStart(); // does not pass the culture of this thread to the new one
        thread.Join();

        Assert.Equal("de-DE", culture);
        Assert.Equal("de-DE", uiCulture);
    }

    [Fact]
    public void AfterApplyTextsAreInTheLanguage()
    {
        LanguageSelector.Apply(AppLanguage.Czech);

        Assert.Equal(ResourceTexts.Read("cs")[nameof(Strings.Main_Settings)], Strings.Main_Settings);
    }
}
