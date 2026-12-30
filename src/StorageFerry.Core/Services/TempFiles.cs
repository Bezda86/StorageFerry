// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace StorageFerry.Core.Services;

/// <summary>
/// Temporary files of the download and the upload (docs/rozbor_m3.md, 6): "&lt;name of the target&gt;.sf-&lt;8 hex
/// characters&gt;.tmp", e.g. "Stav sklepu nářadí.ods.sf-3f9a1c2e.tmp". The name starts with the name of the
/// target, so it is clear which file it belongs to; the random part keeps two operations (or two computers) apart; the
/// extension .tmp keeps it out of the unmanaged files and LibreOffice does not open it. No attribute Hidden: the target
/// would inherit it on the rename.
/// </summary>
public static partial class TempFiles
{
    /// <summary>A temporary file older than this is a leftover of an interrupted operation (an upload never takes so long).</summary>
    public static readonly TimeSpan LeftoverAfter = TimeSpan.FromMinutes(10);

    /// <summary>Folder of the temporary files of the application on this computer: %TEMP%\StorageFerry.</summary>
    public static string DefaultLocalFolder => Path.Combine(Path.GetTempPath(), "StorageFerry");

    /// <summary>Name of a new temporary file for the target name.</summary>
    public static string NameFor(string targetFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFileName);
        return $"{targetFileName}.sf-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}.tmp";
    }

    /// <summary>Path of a new temporary file in the folder of the target ("next to the target").</summary>
    public static string PathNextTo(string targetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        var folder = Path.GetDirectoryName(targetPath) ?? throw new ArgumentException("The path has no folder.", nameof(targetPath));
        return Path.Combine(folder, NameFor(Path.GetFileName(targetPath)));
    }

    /// <summary>The name has the whole pattern of a temporary file of the application (case does not matter, as in Windows).</summary>
    public static bool IsTempFileName(string? name) => !string.IsNullOrEmpty(name) && Pattern().IsMatch(name);

    [GeneratedRegex(@"^.+\.sf-[0-9a-f]{8}\.tmp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
