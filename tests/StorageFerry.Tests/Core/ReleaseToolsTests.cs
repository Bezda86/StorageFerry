// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.RegularExpressions;
using StorageFerry.Core.Updates;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The tools for a release in their source code (docs/rozbor_m5.md, 8.1 and 10). They will be public: every folder comes
/// as a parameter and nothing of the computer of the author is in them.
/// </summary>
public sealed class ReleaseToolsTests
{
    private static string Tool(string name) => File.ReadAllText(Path.Combine(Repository.Root, "tools", name));

    /// <summary>
    /// No path with a drive, no share, no folder of the user – neither for a trial. The script knows two folders of the user
    /// only to refuse them: the data of the application as the place for the result, and the home folder inside the program.
    /// </summary>
    [Theory]
    [InlineData("podpis.cs")]
    [InlineData("vydani.ps1", "if (Test-Inside $full (Join-Path $env:APPDATA $name)) {", "'složka uživatele' = @($env:USERPROFILE)")]
    public void TheTools_HaveNoFixedFolder(string name, params string[] refusals)
    {
        var source = Tool(name);
        foreach (var refusal in refusals)
        {
            Assert.Single(Regex.Matches(source, Regex.Escape(refusal)));
            source = source.Replace(refusal, string.Empty, StringComparison.Ordinal);
        }

        Assert.Empty(Regex.Matches(source, @"\b[A-Za-z]:[\\/](?!/)").Select(match => source[match.Index..Math.Min(source.Length, match.Index + 40)]));
        Assert.DoesNotContain(@"\\", source.Replace(@"\\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        foreach (var folder in new[] { "SpecialFolder", "USERPROFILE", "APPDATA", "GetTempPath", "Zkouska\\" })
            Assert.DoesNotContain(folder, source, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The list is written only after the class of the application has verified it with the keys of the application.</summary>
    [Fact]
    public void TheSignedList_IsVerifiedBeforeItIsWritten()
    {
        var source = Tool("podpis.cs");

        var signed = source.IndexOf("var file = SignedBy(key, list);", StringComparison.Ordinal);
        var verified = source.IndexOf("SignedReleaseList.Verify(file, options.Keys);", StringComparison.Ordinal);
        var written = source.IndexOf("File.WriteAllBytes(target, file);", StringComparison.Ordinal);
        Assert.True(signed >= 0 && signed < verified && verified < written, "The signed list is not verified before it is written.");
        Assert.Single(Regex.Matches(source, @"File\.Write|FileMode\.Create\b|FileMode\.OpenOrCreate"));
    }

    /// <summary>
    /// The command klic-over: a file with a key is known only by a signature that the class of the application accepts, with
    /// one public key of the application after the other. A foreign key ends as an error, and nothing is written.
    /// </summary>
    [Fact]
    public void AKeyFile_IsKnownByItsSignature_AndNothingIsWritten()
    {
        var source = Tool("podpis.cs");
        var check = BodyOf(source, "static int CheckKey(");

        Assert.Contains("SignedBy(key, ", check, StringComparison.Ordinal);
        Assert.Contains("options.Keys.Zip([\"hlavní klíč (Main)\", \"záložní klíč (Backup)\"])", check, StringComparison.Ordinal);
        Assert.Contains("if (!IsAccepted(signed, publicKey))", check, StringComparison.Ordinal);
        Assert.Matches(@"\n    return Fail\([^\n]+\);$", check);
        Assert.Contains("SignedReleaseList.Verify(signed, [publicKey]);", BodyOf(source, "static bool IsAccepted("), StringComparison.Ordinal);
        foreach (var write in new[] { "File.Write", "File.Append", "File.Create", "File.Copy", "File.Move", "File.Delete", "FileStream", "StreamWriter", "Directory.Create" })
            Assert.DoesNotContain(write, check, StringComparison.Ordinal);
        Assert.Equal([ReleaseKeys.Main, ReleaseKeys.Backup], ReleaseKeys.All);
    }

    /// <summary>From the name of a function to the brace that closes it.</summary>
    private static string BodyOf(string source, string function)
    {
        source = source.ReplaceLineEndings("\n");
        var start = source.IndexOf(function, StringComparison.Ordinal);
        Assert.True(start >= 0, function);
        return source[start..source.IndexOf("\n}\n", start, StringComparison.Ordinal)];
    }

    /// <summary>A published release is checked like in the application: nothing is downloaded before its signature is verified.</summary>
    [Fact]
    public void APublishedRelease_IsDownloadedOnlyWithAValidSignature()
    {
        var source = Tool("podpis.cs");

        var verified = source.IndexOf("SignedReleaseList.Verify(signed, options.Keys)", StringComparison.Ordinal);
        var downloaded = source.IndexOf("source.OpenPackageAsync(", StringComparison.Ordinal);
        Assert.True(verified >= 0 && verified < downloaded, "A file is downloaded before the signature is verified.");
        Assert.Contains("var source = new GitHubReleases();", source, StringComparison.Ordinal);
        Assert.DoesNotContain("HttpClient", source, StringComparison.Ordinal);
    }

    /// <summary>The password and other keys come from outside only in a trial; a real release takes them from the console and from the code.</summary>
    [Fact]
    public void OnlyATrial_TakesThePasswordAndTheKeysFromOutside()
    {
        var source = Tool("podpis.cs");

        Assert.Single(Regex.Matches(source, @"Console\.In\b"));
        Assert.Matches(@"if \(options\.IsTrial\)\s+return Console\.In\.ReadLine\(\)", source);
        Assert.Contains("(values.Count > 0 && !isTrial)", source, StringComparison.Ordinal);
        Assert.Contains("isTrial ? [] : ReleaseKeys.All", source, StringComparison.Ordinal);
    }
}
