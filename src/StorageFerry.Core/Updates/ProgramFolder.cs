// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using StorageFerry.Core.Models;

namespace StorageFerry.Core.Updates;

/// <summary>Why the application cannot be updated where it lies (docs/rozbor_m5.md, 2.4).</summary>
public enum UpdateObstacle
{
    /// <summary>It can be updated.</summary>
    None,

    /// <summary>It was started neither from the installation nor from the portable folder, e.g. from Visual Studio.</summary>
    NotPackaged,

    /// <summary>It lies on a server or on the NAS, or it cannot be found out that it does not.</summary>
    OnNetwork,

    /// <summary>The user may not write there, e.g. to C:\Program Files.</summary>
    NotWritable,
}

/// <summary>
/// The folder the application runs from. The installation and the portable folder look the same: Update.exe of Velopack
/// and next to it the subfolder current with the program, which an update replaces as a whole. Velopack writes to this
/// folder at every start, so it is called only when the folder lies on this computer (CLAUDE.md, rules 1 and 14) and the
/// user may write there – otherwise it would write to the profile and ask for an administrator.
/// </summary>
public sealed class ProgramFolder
{
    private const string ProgramSubfolder = "current";

    /// <summary>File of Velopack with the version, in the folder of the program.</summary>
    private const string ManifestName = "sq.version";

    /// <summary>Windows never gives a longer path (UNICODE_STRING).</summary>
    private const int MaxPathLength = 32767;

    private const string DevicePrefix = @"\\?\";
    private const string DeviceUncPrefix = @"\\?\UNC\";

    private ProgramFolder(string? root, UpdateObstacle obstacle)
    {
        Root = root;
        Obstacle = obstacle;
    }

    /// <summary>A program that is neither installed nor portable; nothing is ever deleted next to it.</summary>
    public static ProgramFolder NotPackaged { get; } = new(null, UpdateObstacle.NotPackaged);

    /// <summary>The folder with Update.exe: an update replaces its subfolder current, uninstalling deletes all of it. Null when there is none.</summary>
    public string? Root { get; }

    public UpdateObstacle Obstacle { get; }

    public bool CanBeUpdated => Obstacle == UpdateObstacle.None;

    /// <summary>The folder of the running program.</summary>
    /// <param name="processPath">Full path of StorageFerry.exe.</param>
    public static ProgramFolder Of(string? processPath, IDriveLookup drives) => Of(processPath, drives, RealPathOf);

    /// <summary>The same with the real path given by the caller, so the tests can simulate a link to a server.</summary>
    internal static ProgramFolder Of(string? processPath, IDriveLookup drives, Func<string, string?> realPathOf)
    {
        ArgumentNullException.ThrowIfNull(drives);
        ArgumentNullException.ThrowIfNull(realPathOf);

        if (Path.GetDirectoryName(processPath) is not { } folder
            || Path.GetDirectoryName(folder) is not { } root
            || !string.Equals(Path.GetFileName(folder), ProgramSubfolder, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(Path.Combine(root, "Update.exe"))
            || !File.Exists(Path.Combine(folder, ManifestName)))
        {
            return NotPackaged;
        }

        if (PathRules.IsOnNetwork(root, drives) || realPathOf(processPath!) is not { } real || IsRealPathOnNetwork(real, drives))
            return new ProgramFolder(root, UpdateObstacle.OnNetwork);

        return new ProgramFolder(root, CanWriteTo(root) ? UpdateObstacle.None : UpdateObstacle.NotWritable);
    }

    /// <summary>Velopack could not prepare its files in the folder after all.</summary>
    public ProgramFolder AsNotWritable() => new(Root, UpdateObstacle.NotWritable);

    /// <summary>
    /// The full path is the folder of the application or lies in it. Neither the data of the application nor files of the
    /// user belong there: an update or uninstalling would delete them.
    /// </summary>
    public bool Contains(string fullPath) =>
        Root is not null && PathRules.IsSameOrInside(PathRules.Normalize(Root), PathRules.Normalize(fullPath));

    private static bool IsRealPathOnNetwork(string path, IDriveLookup drives)
    {
        if (path.StartsWith(DeviceUncPrefix, StringComparison.OrdinalIgnoreCase))
            return true;
        return PathRules.IsOnNetwork(path.StartsWith(DevicePrefix, StringComparison.Ordinal) ? path[DevicePrefix.Length..] : path, drives);
    }

    /// <summary>An empty file with a random name that Windows deletes as soon as it is closed; nothing stays in the folder.</summary>
    private static bool CanWriteTo(string folder)
    {
        try
        {
            using var file = new FileStream(Path.Combine(folder, Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Where the file really is: a folder above it may be a link, even to a server. Null when Windows does not tell.</summary>
    private static string? RealPathOf(string path)
    {
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new char[MaxPathLength];
            var length = GetFinalPathNameByHandleW(file, buffer, (uint)buffer.Length, 0);
            return length == 0 || length > buffer.Length ? null : new string(buffer, 0, (int)length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
