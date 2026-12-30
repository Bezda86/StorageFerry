// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Localization;

/// <summary>The generated properties of Strings return the texts of the current UI culture.</summary>
[Collection(CultureCollection.Name)]
public sealed class StringsCultureTests : CultureTestBase
{
    [Theory]
    [InlineData("en-GB", "en")]
    [InlineData("de-DE", "de")]
    [InlineData("cs-CZ", "cs")]
    public void PropertiesReturnTextsOfCurrentUiCulture(string uiCulture, string language)
    {
        var expected = ResourceTexts.Read(language);

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(uiCulture);

        Assert.All(ResourceTexts.GeneratedProperties(), property =>
            Assert.Equal(expected[property.Name], (string?)property.GetValue(null)));
    }
}
