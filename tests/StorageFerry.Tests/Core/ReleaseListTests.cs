// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The signed list of releases (docs/rozbor_m5.md, 3.1; CLAUDE.md, rule 14): without the signature of the author nothing in
/// it is read, and only a complete entry with a higher version is offered. The keys are created for each test.
/// </summary>
public sealed class ReleaseListTests : IDisposable
{
    private const string Hash = "0B2C5E7F9A1D3C5B7E9F1A3C5D7B9E1F3A5C7D9B1E3F5A7C9D1B3E5F7A9C1D3B";

    private readonly ECDsa _main = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _backup = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly TempWorkspace _ws = new();

    public void Dispose()
    {
        _main.Dispose();
        _backup.Dispose();
        _ws.Dispose();
    }

    private string[] Keys => [PublicPart(_main), PublicPart(_backup)];

    private static string PublicPart(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    private static byte[] Sign(ECDsa key, byte[] list) => key.SignData(list, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    private static byte[] ListOf(params string[] entries) => Encoding.UTF8.GetBytes($$"""{ "Assets": [ {{string.Join(", ", entries)}} ] }""");

    /// <summary>An entry of vpk; <paramref name="change"/> is the property that differs and its value in JSON (null = missing).</summary>
    private static string Entry(string version = "1.0.1", (string Name, string? Json)? change = null)
    {
        var entry = new JsonObject
        {
            ["PackageId"] = "StorageFerry",
            ["Version"] = version,
            ["Type"] = "Full",
            ["FileName"] = $"StorageFerry-{version}-full.nupkg",
            ["SHA1"] = "3F786850E387550FDAB836ED7E6DC881DE23001B",
            ["SHA256"] = Hash,
            ["Size"] = 67_900_000,
        };
        if (change is { } other)
        {
            entry.Remove(other.Name);
            if (other.Json is not null)
                entry[other.Name] = JsonNode.Parse(other.Json);
        }
        return entry.ToJsonString();
    }

    private static Release? Offered(byte[] list, string running = "1.0.0") =>
        ReleaseList.Parse(list, "StorageFerry").NewerThan(Version.Parse(running));

    private void AssertUntrusted(byte[] file, params string[] keys) =>
        Assert.Equal(Strings.Update_BadSignature, Assert.Throws<UntrustedReleaseException>(() => SignedReleaseList.Verify(file, keys)).Message);

    // ------------------------------------------------------------------ The signature

    /// <summary>The list comes back byte for byte, whichever of the two keys signed it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AListSignedByOneOfTheKeys_IsVerified(bool main)
    {
        var list = ListOf(Entry());

        var file = SignedReleaseList.Write(list, Sign(main ? _main : _backup, list));

        Assert.Equal(list, SignedReleaseList.Verify(file, Keys));
        Assert.True(file.Length < 2048, $"{file.Length} B");
    }

    /// <summary>The format does not depend on the class that signs in these tests: the example of RFC 6979, A.2.5 (P-256, SHA-256, "sample").</summary>
    [Fact]
    public void ThePublishedExample_IsVerified()
    {
        const string rfcKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEYP7UuiVanTHJYet0xjVtaMBJuJI7Yfps5mliLmDyn7Z5A/4QCLi8maQa6elWKLxk8vGyDC1+n1F3o8KU1EYimQ==";
        var signature = Convert.FromHexString("EFD48B2AACB6A8FD1140DD9CD45E81D69D2C877B56AAF991C34D0EA84EAF3716F7CB1C942D657C41D436C7A1B6E29F65F3E900DBB9AFF4064DC4AB2F843ACDA8");
        var file = Encoding.UTF8.GetBytes($$"""{ "List": "c2FtcGxl", "Signature": "{{Convert.ToBase64String(signature)}}" }""");

        Assert.Equal("sample", Encoding.UTF8.GetString(SignedReleaseList.Verify(file, [rfcKey])));
        AssertUntrusted(file, Keys);
    }

    /// <summary>A changed list or signature. The list here is no JSON at all: the error is still about the signature, so nobody has read it.</summary>
    [Fact]
    public void AChangedListOrSignature_IsRefused()
    {
        var list = Encoding.UTF8.GetBytes("{ tohle není seznam");
        var signature = Sign(_main, list);
        Assert.Equal(list, SignedReleaseList.Verify(SignedReleaseList.Write(list, signature), Keys));

        byte[] changedList = [.. list];
        changedList[3] ^= 1;
        byte[] changedSignature = [.. signature];
        changedSignature[5] ^= 1;
        AssertUntrusted(SignedReleaseList.Write(changedList, signature), Keys);
        AssertUntrusted(SignedReleaseList.Write(list, changedSignature), Keys);
        foreach (var other in new byte[][] { [], new byte[64], signature[..63], [.. signature, 0], _main.SignData(list, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence) })
            AssertUntrusted(SignedReleaseList.Write(list, other), Keys);
    }

    /// <summary>Another key signed it, or the application has no keys.</summary>
    [Fact]
    public void AListSignedBySomebodyElse_IsRefused()
    {
        var list = ListOf(Entry());
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        AssertUntrusted(SignedReleaseList.Write(list, Sign(other, list)), Keys);
        AssertUntrusted(SignedReleaseList.Write(list, Sign(_main, list)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{ tohle není JSON")]
    [InlineData("<html>404</html>")]
    [InlineData("""{ "List": "tohle není base64!", "Signature": "" }""")]
    [InlineData("""{ "List": 5, "Signature": 6 }""")]
    [InlineData("""{ "List": "e30=" }""")]
    [InlineData("""{ "Signature": "e30=" }""")]
    public void AFileWithoutASignedList_IsRefused(string file) => AssertUntrusted(Encoding.UTF8.GetBytes(file), Keys);

    [Fact]
    public void AFileOverTheLimit_IsRefusedEvenWithAValidSignature()
    {
        var list = ListOf(Entry());
        var file = SignedReleaseList.Write(list, Sign(_main, list));

        var padded = new byte[SignedReleaseList.MaxBytes + 1];
        Array.Fill(padded, (byte)' ');
        file.CopyTo(padded, 0);

        Assert.Equal(list, SignedReleaseList.Verify(padded.AsSpan(0, SignedReleaseList.MaxBytes), Keys));
        AssertUntrusted(padded, Keys);
    }

    // ------------------------------------------------------------------ The list

    [Fact]
    public void ANewerVersion_IsOfferedWithItsPackage()
    {
        var release = Offered(ListOf(Entry()));

        Assert.Equal(new Release(new Version(1, 0, 1), new ReleaseFile("StorageFerry-1.0.1-full.nupkg", 67_900_000, Hash)), release);
    }

    /// <summary>The order of versions is by numbers, not by letters; neither the same nor an older version is offered.</summary>
    [Theory]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("1.0.1", "1.0.1", false)]
    [InlineData("1.0.1", "1.0.2", false)]
    [InlineData("1.10.0", "1.9.0", true)]
    [InlineData("1.9.0", "1.10.0", false)]
    [InlineData("2.0.0", "1.99.99", true)]
    [InlineData("0.4.3", "0.4.2", true)]
    public void OnlyAHigherVersion_IsOffered(string listed, string running, bool offered)
    {
        Assert.Equal(offered ? Version.Parse(listed) : null, Offered(ListOf(Entry(listed)), running)?.Version);
    }

    [Fact]
    public void OfSeveralVersions_TheHighestIsOffered()
    {
        var list = ListOf(Entry("1.0.1"), Entry("1.10.0"), Entry("1.9.0"));

        Assert.Equal(new Version(1, 10, 0), Offered(list)?.Version);
        Assert.Equal(new Version(1, 10, 0), Offered(list, "1.9.5")?.Version);
    }

    /// <summary>The application takes nothing it does not know exactly: another application, a delta package, a path in the name, no SHA-256 …</summary>
    [Theory]
    [InlineData("PackageId", "\"StorageFerryTest\"")]
    [InlineData("PackageId", "\"storageferry\"")]
    [InlineData("PackageId", null)]
    [InlineData("Type", "\"Delta\"")]
    [InlineData("Type", "1")]
    [InlineData("Type", null)]
    [InlineData("Version", "\"1.0\"")]
    [InlineData("Version", "\"1.0.1.2\"")]
    [InlineData("Version", "\"1.0.1-beta\"")]
    [InlineData("Version", "\" 1.0.1\"")]
    [InlineData("Version", "\"1.0.1\\n\"")]
    [InlineData("Version", "\"1.0.999999999999\"")]
    [InlineData("Version", null)]
    [InlineData("FileName", "\"..\\\\StorageFerry.nupkg\"")]
    [InlineData("FileName", "\"../StorageFerry.nupkg\"")]
    [InlineData("FileName", "\"C:StorageFerry.nupkg\"")]
    [InlineData("FileName", "\"StorageFerry.nupkg:jiny\"")]
    [InlineData("FileName", "\"..\"")]
    [InlineData("FileName", "\"\"")]
    [InlineData("FileName", null)]
    [InlineData("SHA256", null)]
    [InlineData("SHA256", "null")]
    [InlineData("SHA256", "\"\"")]
    [InlineData("SHA256", "\"0B2C5E7F\"")]
    [InlineData("SHA256", "\"XB2C5E7F9A1D3C5B7E9F1A3C5D7B9E1F3A5C7D9B1E3F5A7C9D1B3E5F7A9C1D3B\"")]
    [InlineData("Size", null)]
    [InlineData("Size", "0")]
    [InlineData("Size", "-5")]
    [InlineData("Size", "\"67900000\"")]
    public void AnEntryThatIsNotComplete_IsNotOffered(string property, string? json)
    {
        Assert.Null(Offered(ListOf(Entry(change: (property, json)))));
        Assert.Equal(new Version(1, 0, 2), Offered(ListOf(Entry(change: (property, json)), Entry("1.0.2")))?.Version);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "Assets": [] }""")]
    [InlineData("""{ "Assets": 5 }""")]
    [InlineData("""{ "Assets": [ 5, null, "StorageFerry" ] }""")]
    public void AListWithoutEntries_OffersNothing(string list) => Assert.Null(Offered(Encoding.UTF8.GetBytes(list)));

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{ tohle není JSON")]
    public void WhatIsNoList_IsAnError(string list) =>
        Assert.ThrowsAny<JsonException>(() => ReleaseList.Parse(Encoding.UTF8.GetBytes(list), "StorageFerry"));

    // ------------------------------------------------------------------ The files for the first installation

    /// <summary>The tool that signs adds Setup.exe and Portable.zip to the list of vpk; the entry for the update stays as it is.</summary>
    [Fact]
    public void TheFilesForTheFirstInstallation_AreInTheSignedList()
    {
        var setup = Path.Combine(_ws.Root, "StorageFerry-win-Setup.exe");
        var portable = Path.Combine(_ws.Root, "StorageFerry-win-Portable.zip");
        TempWorkspace.WriteFile(setup, "instalace", DateTime.UtcNow);
        TempWorkspace.WriteFile(portable, "portable", DateTime.UtcNow);
        var vpk = ListOf(Entry());

        var list = ReleaseList.AddDownloads(vpk, [ReleaseFile.Of(setup), ReleaseFile.Of(portable)]);

        var read = ReleaseList.Parse(list, "StorageFerry");
        Assert.Equal(Offered(vpk), Assert.Single(read.Releases));
        Assert.Equal(["StorageFerry-win-Setup.exe", "StorageFerry-win-Portable.zip"], read.Downloads.Select(file => file.FileName));
        Assert.True(read.Downloads[0].Matches(setup));
        Assert.True(read.Downloads[1].Matches(portable));
        Assert.False(read.Downloads[0].Matches(portable));

        var before = JsonNode.Parse(vpk)!["Assets"]!.ToJsonString();
        Assert.Equal(before, JsonNode.Parse(list)!["Assets"]!.ToJsonString());
    }

    /// <summary>A file that is missing, has another size or the same size and another content is not the one of the list.</summary>
    [Fact]
    public void OnlyTheSameFile_Matches()
    {
        var path = Path.Combine(_ws.Root, "StorageFerry-win-Setup.exe");
        TempWorkspace.WriteFile(path, "instalace", DateTime.UtcNow);
        var file = ReleaseFile.Of(path);
        Assert.Equal((Path.GetFileName(path), 9L), (file.FileName, file.Size));
        Assert.True(file.Matches(path));
        Assert.True((file with { Sha256 = file.Sha256.ToLowerInvariant() }).Matches(path));

        foreach (var other in new[] { "instalacE", "instalac", "instalace1", string.Empty })
        {
            TempWorkspace.WriteFile(path, other, DateTime.UtcNow);
            Assert.False(file.Matches(path), other);
        }

        File.Delete(path);
        Assert.False(file.Matches(path));
    }

    // ------------------------------------------------------------------ The keys in the code

    /// <summary>
    /// Both keys of the author are there: two different ones on the curve P-256, and none of them is the published key of
    /// RFC 6979 that the analysis was tried with. A mistake in one letter would not be a point on the curve.
    /// </summary>
    [Fact]
    public void TheKeysInTheCode_AreTwoRealOnes()
    {
        string[] keys = [ReleaseKeys.Main, ReleaseKeys.Backup];

        Assert.Equal(keys, ReleaseKeys.All);
        Assert.Equal(2, keys.Distinct(StringComparer.Ordinal).Count());
        foreach (var key in keys)
        {
            using var read = ECDsa.Create();
            read.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            var point = read.ExportParameters(includePrivateParameters: false);
            Assert.Equal(ECCurve.NamedCurves.nistP256.Oid.Value, point.Curve.Oid.Value);
            Assert.NotEqual("60FED4BA255A9D31C961EB74C6356D68C049B8923B61FA6CE669622E60F29FB6", Convert.ToHexString(point.Q.X!));
        }
    }
}
