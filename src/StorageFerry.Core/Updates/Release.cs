// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;

namespace StorageFerry.Core.Updates;

/// <summary>A released version and the package that updates the application to it.</summary>
public sealed record Release(Version Version, ReleaseFile Package);

/// <summary>A file of a release as the signed list describes it.</summary>
/// <param name="FileName">The name alone, never with a folder.</param>
/// <param name="Size">In bytes.</param>
/// <param name="Sha256">64 hexadecimal digits in upper case.</param>
public sealed record ReleaseFile(string FileName, long Size, string Sha256)
{
    /// <summary>The description of a file on this computer.</summary>
    public static ReleaseFile Of(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return new(Path.GetFileName(path), new FileInfo(path).Length, FileOps.ComputeHash(path));
    }

    /// <summary>The file on this computer is the one of the list: the same size and content. A missing file is not.</summary>
    public bool Matches(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length == Size && string.Equals(FileOps.ComputeHash(path), Sha256, StringComparison.OrdinalIgnoreCase);
    }
}
