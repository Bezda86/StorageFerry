// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Localization;

/// <summary>
/// Texts that are the same in every language: the name of the application, the names of the languages, the places of the
/// folders and the texts put together only of other ones.
/// </summary>
public sealed class UntranslatedTextsTests
{
    [Theory]
    [InlineData(nameof(Strings.App_Name), "StorageFerry")]
    [InlineData(nameof(Strings.Language_English), "English")]
    [InlineData(nameof(Strings.Language_German), "Deutsch")]
    [InlineData(nameof(Strings.Language_Czech), "Čeština")]
    [InlineData(nameof(Strings.Folder_Place_Server), "Server")]
    [InlineData(nameof(Strings.Folder_Place_Pc), "PC")]
    [InlineData(nameof(Strings.Folder_Place_Nas), "NAS")]
    [InlineData(nameof(Strings.Lock_App_LibreOffice), "LibreOffice")]
    [InlineData(nameof(Strings.Lock_App_MicrosoftOffice), "Microsoft Office")]
    [InlineData(nameof(Strings.Log_CheckSummaryItem), "{0}: {1}")]
    [InlineData(nameof(Strings.Main_Title_DataFolder), "{0} – {1}")]
    public void TextIsTheSameInAllLanguages(string key, string text)
    {
        foreach (var language in new[] { "en", "de", "cs" })
            Assert.Equal(text, ResourceTexts.Read(language)[key]);
    }
}
