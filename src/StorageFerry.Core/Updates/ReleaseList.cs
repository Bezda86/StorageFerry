// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StorageFerry.Core.Updates;

/// <summary>
/// The list of releases as vpk writes it (releases.win.json), with the files for the first installation that
/// tools/podpis.cs adds (docs/rozbor_m5.md, 3.1). It is read only after its signature was verified
/// (<see cref="SignedReleaseList"/>). An entry that is not exactly what the application needs is left out.
/// </summary>
/// <param name="Releases">The packages for the update.</param>
/// <param name="Downloads">Setup.exe and Portable.zip. The application never downloads them; the release script checks them.</param>
public sealed partial record ReleaseList(IReadOnlyList<Release> Releases, IReadOnlyList<ReleaseFile> Downloads)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Reads the list of the application <paramref name="packageId"/>.</summary>
    /// <exception cref="JsonException">The text is no list.</exception>
    public static ReleaseList Parse(ReadOnlyMemory<byte> json, string packageId)
    {
        using var document = JsonDocument.Parse(json);
        return new ReleaseList(
            Entries(document.RootElement, "Assets").Select(entry => ReleaseOf(entry, packageId)).OfType<Release>().ToList(),
            Entries(document.RootElement, "Downloads").Select(FileOf).OfType<ReleaseFile>().ToList());
    }

    /// <summary>The highest version above the running one, or null: neither the same nor an older version is ever offered (CLAUDE.md, rule 14).</summary>
    public Release? NewerThan(Version running) =>
        Releases.Where(release => release.Version > running).MaxBy(release => release.Version);

    /// <summary>A version in the form 1.0.1, or null.</summary>
    public static Version? VersionOf(string? text) =>
        text is not null && VersionPattern().IsMatch(text) ? Version.Parse(text) : null;

    /// <summary>
    /// The list of vpk with the files for the first installation, so that the signature covers them too; for the tool that
    /// signs (tools/podpis.cs).
    /// </summary>
    public static byte[] AddDownloads(ReadOnlySpan<byte> json, IEnumerable<ReleaseFile> downloads)
    {
        var list = JsonNode.Parse(json)!.AsObject();
        list["Downloads"] = new JsonArray([.. downloads.Select(file => new JsonObject { ["FileName"] = file.FileName, ["SHA256"] = file.Sha256, ["Size"] = file.Size })]);
        return Encoding.UTF8.GetBytes(list.ToJsonString(Indented));
    }

    private static List<JsonElement> Entries(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("The list of releases is not an object.");
        return root.TryGetProperty(name, out var entries) && entries.ValueKind == JsonValueKind.Array
            ? entries.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object).ToList()
            : [];
    }

    private static Release? ReleaseOf(JsonElement entry, string packageId) =>
        TextOf(entry, "PackageId") == packageId
        && TextOf(entry, "Type") == "Full"
        && VersionOf(TextOf(entry, "Version")) is { } version
        && FileOf(entry) is { } file
            ? new Release(version, file)
            : null;

    private static ReleaseFile? FileOf(JsonElement entry) =>
        TextOf(entry, "FileName") is { } name && FileNamePattern().IsMatch(name)
        && TextOf(entry, "SHA256") is { } hash && HashPattern().IsMatch(hash)
        && entry.TryGetProperty("Size", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out var length) && length > 0
            ? new ReleaseFile(name, length, hash.ToUpperInvariant())
            : null;

    private static string? TextOf(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")]
    private static partial Regex VersionPattern();

    /// <summary>A name for a file and for an address: no folder, no stream after a colon, no space.</summary>
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z")]
    private static partial Regex FileNamePattern();

    [GeneratedRegex(@"\A[0-9A-Fa-f]{64}\z")]
    private static partial Regex HashPattern();
}
