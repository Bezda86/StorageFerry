// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections;
using System.Globalization;
using System.Reflection;
using StorageFerry.Localization;

namespace StorageFerry.Tests.TestSupport;

/// <summary>Texts of Strings.resx and its translations exactly as they were compiled.</summary>
internal static class ResourceTexts
{
    /// <summary>
    /// Reads the texts of one language (en, de, cs) from the main assembly or from the satellite assembly,
    /// without falling back to English for missing keys.
    /// </summary>
    public static Dictionary<string, string> Read(string language)
    {
        var culture = language == "en" ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(language);
        var resources = Strings.ResourceManager.GetResourceSet(culture, createIfNotExists: true, tryParents: false);
        Assert.True(resources is not null, $"Texts for '{language}' were not found (missing satellite assembly?).");

        return resources.Cast<DictionaryEntry>()
            .ToDictionary(entry => (string)entry.Key, entry => entry.Value as string ?? string.Empty);
    }

    /// <summary>The generated properties of <see cref="Strings"/>, one for each key.</summary>
    public static IEnumerable<PropertyInfo> GeneratedProperties() =>
        typeof(Strings).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(property => property.PropertyType == typeof(string));
}
