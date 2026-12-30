// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Security.Cryptography;
using System.Text.Json;
using StorageFerry.Localization;

namespace StorageFerry.Core.Updates;

/// <summary>
/// The only file the application reads where the releases are (docs/rozbor_m5.md, 3.1): the exact bytes of the list and
/// their signature, ECDSA P-256 with SHA-256. Both in one file, so they never come from two different releases.
/// </summary>
public static class SignedReleaseList
{
    /// <summary>The file has about 1 kB; more than this is never read.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>r and s, 32 bytes each (IEEE P1363).</summary>
    private const int SignatureBytes = 64;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// The bytes of the list when one of the keys signed them. Until then nothing in the list is looked at (CLAUDE.md,
    /// rule 14).
    /// </summary>
    /// <param name="file">The whole file.</param>
    /// <param name="publicKeys">SubjectPublicKeyInfo in base64 (<see cref="ReleaseKeys"/>).</param>
    /// <exception cref="UntrustedReleaseException">No key signed the list, or the file is not one with a signed list at all.</exception>
    public static byte[] Verify(ReadOnlySpan<byte> file, IReadOnlyCollection<string> publicKeys)
    {
        ArgumentNullException.ThrowIfNull(publicKeys);

        if (file.Length <= MaxBytes
            && Read(file) is { List: { } list, Signature: { Length: SignatureBytes } signature }
            && publicKeys.Any(key => IsSignedBy(key, list, signature)))
        {
            return list;
        }

        throw new UntrustedReleaseException(Strings.Update_BadSignature);
    }

    /// <summary>The file with the list and its signature; for the tool that signs (tools/podpis.cs).</summary>
    public static byte[] Write(byte[] list, byte[] signature) =>
        JsonSerializer.SerializeToUtf8Bytes(new SignedList(list, signature), Indented);

    private static SignedList? Read(ReadOnlySpan<byte> file)
    {
        try
        {
            return JsonSerializer.Deserialize<SignedList>(file);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsSignedBy(string publicKey, byte[] list, byte[] signature)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        return key.VerifyData(list, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    /// <summary>The file: both parts in base64.</summary>
    private sealed record SignedList(byte[]? List, byte[]? Signature);
}
