// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.RegularExpressions;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Which files of the managed folders are never transferred (CLAUDE.md, rule 11; docs/rozbor_m4c.md, 2): the end of the
/// name decides, and a character that changes the direction of writing anywhere in the path. Only texts, no files: an
/// antivirus deletes a file that hides the end of a program with such a character.
/// </summary>
public sealed partial class TransferRulesTests
{
    private static string BlockedType(string extension) => TextFormat.Format(Strings.FolderFile_BlockedType, extension);

    /// <summary>
    /// The user finds the list in README.md – the reason in the window says so. It is the table under the marker, whatever
    /// the language of the text around. The folder verejne/ is only where the application is developed: the README in it
    /// becomes the README of the published repository.
    /// </summary>
    [Fact]
    public void TheListInTheReadme_IsTheSame()
    {
        var published = Path.Combine(Repository.Root, "verejne", "README.md");
        var files = new List<string> { Path.Combine(Repository.Root, "README.md") };
        if (File.Exists(published))
            files.Add(published);

        Assert.All(files, file =>
        {
            var parts = File.ReadAllText(file).ReplaceLineEndings("\n").Split("\n<!-- blocked-extensions -->\n");
            Assert.Equal(2, parts.Length);

            var listed = parts[1].Split('\n')
                .SkipWhile(string.IsNullOrWhiteSpace)
                .TakeWhile(line => line.StartsWith('|'))
                .SelectMany(line => CodeSpan().Matches(line))
                .SelectMany(span => span.Groups[1].Value.Split(' '))
                .ToList();

            Assert.Equal(89, listed.Count);
            Assert.Equal(listed.Order(StringComparer.Ordinal), TransferRules.BlockedExtensions.Order(StringComparer.Ordinal));
        });
    }

    [Fact]
    public void EveryTypeOfTheList_IsNotTransferred_WhateverTheCase()
    {
        foreach (var extension in TransferRules.BlockedExtensions)
        {
            Assert.Equal((true, BlockedType(extension)), (TransferRules.IsBlocked("Nástroj" + extension), TransferRules.ReasonOf("Nástroj" + extension)));
            var upper = @"SKLEP\NÁSTROJ" + extension.ToUpperInvariant();
            Assert.Equal((true, BlockedType(extension)), (TransferRules.IsBlocked(upper), TransferRules.ReasonOf(upper)));
        }
    }

    /// <summary>Windows drops the spaces and dots at the end of a name, so the program is what it would open.</summary>
    [Theory]
    [InlineData("faktura.pdf.exe", ".exe")]
    [InlineData("faktura.exe ", ".exe")]
    [InlineData("faktura.exe.", ".exe")]
    [InlineData("faktura.exe. .", ".exe")]
    [InlineData(".lnk", ".lnk")]
    [InlineData(@"firma.com\Programy\start.cmd", ".cmd")]
    public void TheEndOfTheName_Decides(string relativePath, string extension)
    {
        Assert.True(TransferRules.IsBlocked(relativePath));
        Assert.Equal(BlockedType(extension), TransferRules.ReasonOf(relativePath));
    }

    [Theory]
    [InlineData("faktura.exe.pdf")]
    [InlineData("faktura.exe1")]
    [InlineData("exe")]
    [InlineData("bez přípony")]
    [InlineData(@"firma.com\Výkres.pdf")]
    [InlineData("Ceník.ods")]
    [InlineData("Ceník s makry.xlsm")]
    [InlineData("Dopis s makry.docm")]
    [InlineData("Evidence.mdb")]
    [InlineData("Archiv.zip")]
    [InlineData("Stránka.html")]
    [InlineData("Logo.svg")]
    [InlineData("Román A1.JPG")]
    [InlineData("Štítek.lbx")]
    [InlineData("Poznámka.txt")]
    public void OtherFiles_AreTransferred(string relativePath)
    {
        Assert.False(TransferRules.IsBlocked(relativePath));
        Assert.Null(TransferRules.ReasonOf(relativePath));
    }

    [Theory]
    [InlineData(0x202A)]
    [InlineData(0x202B)]
    [InlineData(0x202C)]
    [InlineData(0x202D)]
    [InlineData(0x202E)]
    [InlineData(0x2066)]
    [InlineData(0x2067)]
    [InlineData(0x2068)]
    [InlineData(0x2069)]
    public void ACharacterThatChangesTheDirection_IsNotTransferred_AlsoInASubfolder(int code)
    {
        var character = (char)code;
        var reason = TextFormat.Format(Strings.FolderFile_BlockedName, $"U+{code:X4}");

        foreach (var path in new[] { $"Výkres{character}fdp.txt", $@"Sklep{character}\Román A1.jpg", $"{character}Výkres.txt", $"Výkres.txt{character}" })
            Assert.Equal((true, reason), (TransferRules.IsBlocked(path), TransferRules.ReasonOf(path)));
        Assert.True(TransferRules.IsFolderBlocked($"Sklep{character}"));
        Assert.Equal($"Výkres[U+{code:X4}]fdp.txt", TransferRules.Visible($"Výkres{character}fdp.txt"));
    }

    /// <summary>The marks hide no end of a name, and Windows itself puts the first two into a copied date (docs/rozbor_m4c.md, 2.2).</summary>
    [Theory]
    [InlineData(0x200E)]
    [InlineData(0x200F)]
    [InlineData(0x061C)]
    [InlineData(0x2029)]
    [InlineData(0x202F)]
    [InlineData(0x2065)]
    [InlineData(0x206A)]
    public void OtherInvisibleCharacters_AreTransferred(int code)
    {
        var name = $"Foto {(char)code}26. 12. 2026.jpg";

        Assert.False(TransferRules.IsBlocked(name));
        Assert.Null(TransferRules.ReasonOf(name));
        Assert.Equal(name, TransferRules.Visible(name));
    }

    /// <summary>"Fakturaexe.pdf" on the screen: the name says what the file is, the hidden character is written out.</summary>
    [Fact]
    public void AProgramThatLooksLikeADocument_IsAProgram()
    {
        const string name = "Faktura\u202Efdp.exe";

        Assert.Equal(BlockedType(".exe"), TransferRules.ReasonOf(name));
        Assert.Equal("Faktura[U+202E]fdp.exe", TransferRules.Visible(name));
    }

    /// <summary>A folder is no program, whatever the end of its name.</summary>
    [Fact]
    public void AFolder_IsBlockedOnlyByACharacter()
    {
        Assert.False(TransferRules.IsFolderBlocked("firma.com"));
        Assert.True(TransferRules.IsFolderBlocked("firma\u2067.com"));
    }

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex CodeSpan();
}
