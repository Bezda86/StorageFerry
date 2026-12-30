// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Models;

/// <summary>
/// What Windows knows about the drive letters of this computer (docs/rozbor_m1c.md, 3.1): the type of a drive and the UNC
/// path a network drive is mapped to. Both come from the list of connections of Windows; the network is not touched.
/// The implementation is in the WPF project (WindowsDriveLookup); the tests give their own drives.
/// </summary>
public interface IDriveLookup
{
    /// <summary>Type of the drive of a root such as "D:\". A remembered network drive that is not connected now is NoRootDirectory.</summary>
    DriveType TypeOf(string root);

    /// <summary>
    /// UNC path the drive letter such as "U:" is mapped to – also when it is remembered but not connected now – or null
    /// when it is no network drive or Windows does not tell.
    /// </summary>
    string? UncPathOf(string drive);
}

/// <summary>Where a full path lies (<see cref="PathRules.ServerOf"/>).</summary>
public enum PathLocation
{
    /// <summary>On a disk of this computer (fixed, removable …).</summary>
    Local,

    /// <summary>On a server of the network; <see cref="PathServer.Server"/> is its name.</summary>
    Server,

    /// <summary>It cannot be found out: a drive letter Windows tells no UNC path for and that is no disk of this computer.</summary>
    Unknown,
}

/// <summary>Where a full path lies, with the name of the server when it is on one.</summary>
public readonly record struct PathServer(PathLocation Location, string? Server)
{
    public static PathServer Local => new(PathLocation.Local, null);

    public static PathServer Unknown => new(PathLocation.Unknown, null);

    public static PathServer On(string server) => new(PathLocation.Server, server);
}

/// <summary>Every drive letter is a disk of this computer, only a UNC path lies on the network (<see cref="AppSettings.ValidateLoaded"/>).</summary>
internal sealed class LocalDrives : IDriveLookup
{
    public DriveType TypeOf(string root) => DriveType.Fixed;

    public string? UncPathOf(string drive) => null;
}

/// <summary>
/// Answers of Windows about the drives, each asked once: one check of the settings asks for the same letters many times
/// and a slow answer is waited for only once.
/// </summary>
internal sealed class DriveLookupCache(IDriveLookup drives) : IDriveLookup
{
    private readonly Dictionary<string, DriveType> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _uncPaths = new(StringComparer.OrdinalIgnoreCase);

    public DriveType TypeOf(string root)
    {
        if (!_types.TryGetValue(root, out var type))
            _types[root] = type = drives.TypeOf(root);
        return type;
    }

    public string? UncPathOf(string drive)
    {
        if (!_uncPaths.TryGetValue(drive, out var path))
            _uncPaths[drive] = path = drives.UncPathOf(drive);
        return path;
    }
}
