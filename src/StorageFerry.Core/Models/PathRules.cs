// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Net;

namespace StorageFerry.Core.Models;

/// <summary>
/// Rules for the paths and names in the settings (docs/rozbor_m1b.md, 4.2; docs/rozbor_m1c.md, 3). They work only with
/// the text of the paths; the disk and the network are not touched. Of a drive letter only what Windows knows without
/// the network is asked (<see cref="IDriveLookup"/>): its type and the UNC path of a network drive.
/// </summary>
public static class PathRules
{
    /// <summary>
    /// A full path: fully qualified (D:\…, \\server\share\…), a UNC path with the server and the shared folder, and not
    /// a device path \\?\ or \\.\ (dialogs of Windows never give them and the comparison would not recognize them).
    /// </summary>
    public static bool IsFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var text = path.Trim();
        if (!Path.IsPathFullyQualified(text))
            return false;

        if (IsUnc(text))
        {
            var normalized = text.Replace('/', '\\');
            if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal) || normalized.StartsWith(@"\\.\", StringComparison.Ordinal))
                return false;

            var parts = normalized.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                return false;
        }

        try
        {
            _ = Path.GetFullPath(text);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// The path as Windows understands it: "/" as "\", without "." and "..", without dots and spaces at the end of the
    /// names and without a separator at the end (the root of a disk keeps it: D:\). Only for full paths.
    /// </summary>
    public static string Normalize(string fullPath) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath.Trim()));

    /// <summary>
    /// Two full paths are the same folder or one lies inside the other – case and the separator at the end do not
    /// matter. D:\Úkoly\UKÁZKA and D:\Úkoly\UKÁZKA 1 do not overlap; the root of a disk D:\ contains all of the disk.
    /// </summary>
    public static bool Overlap(string a, string b)
    {
        var first = Normalize(a);
        var second = Normalize(b);
        return IsSameOrInside(first, second) || IsSameOrInside(second, first);
    }

    /// <summary>The file lies directly in the folder (not in its subfolder); both are full paths.</summary>
    public static bool IsDirectlyIn(string folder, string filePath)
    {
        var parent = Path.GetDirectoryName(Normalize(filePath));
        return parent is not null && string.Equals(Normalize(parent), Normalize(folder), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A valid name of a file or a folder: filled in, without \ / : * ? " &lt; &gt; | and control characters,
    /// not "." or "..", and without a dot at the end (Windows would drop it, so the folder would get another name).
    /// </summary>
    public static bool IsValidName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        var text = name.Trim();
        return text.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && text is not "." and not ".."
            && !text.EndsWith('.');
    }

    /// <summary>
    /// The full path lies on the network: a UNC path, a network drive, or a drive letter Windows knows a UNC path for.
    /// The last one is a remembered network drive that is not connected now: its type is NoRootDirectory as that of
    /// a disconnected USB disk (docs/rozbor_m1c.md, 3.1). A disconnected USB disk is not on the network.
    /// </summary>
    public static bool IsOnNetwork(string fullPath, IDriveLookup drives)
    {
        ArgumentNullException.ThrowIfNull(drives);

        var text = fullPath.Trim();
        if (IsUnc(text))
            return true;

        try
        {
            var root = DriveRootOf(text);
            return root is not null && drives.TypeOf(root) switch
            {
                DriveType.Network => true,
                DriveType.NoRootDirectory or DriveType.Unknown => UncPathOfDrive(root, drives) is not null,
                _ => false,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Where the full path lies (docs/rozbor_m1c.md, 3.1): the server of a UNC path from its text; the server of a drive
    /// letter from the UNC path Windows tells for it (also for a remembered drive that is not connected now); a disk of
    /// this computer is local. A drive letter that is neither is unknown – it may lead to a server later.
    /// </summary>
    public static PathServer ServerOf(string fullPath, IDriveLookup drives)
    {
        ArgumentNullException.ThrowIfNull(drives);

        var text = fullPath.Trim();
        if (IsUnc(text))
            return HostOf(text) is { } server ? PathServer.On(server) : PathServer.Unknown;

        try
        {
            var root = DriveRootOf(text);
            if (root is null)
                return PathServer.Unknown;

            if (drives.TypeOf(root) is not (DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown))
                return PathServer.Local;

            return UncPathOfDrive(root, drives) is { } unc && HostOf(unc) is { } host ? PathServer.On(host) : PathServer.Unknown;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return PathServer.Unknown;
        }
    }

    /// <summary>
    /// Two names of servers name the same server (docs/rozbor_m1c.md, 3.1). Case, a dot at the end and a suffix of
    /// WebDAV (server@SSL, server@8080) do not matter, and unless one of them is an IP address only the first part of
    /// the name counts: server is the same as server.firma.local. An IP address and a name cannot be compared without
    /// asking the DNS (which may wait long without the VPN), so they are never the same.
    /// </summary>
    public static bool SameServer(string first, string second)
    {
        var a = HostName(first);
        var b = HostName(second);
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;

        if (IsIpAddress(a) || IsIpAddress(b))
            return false;

        return string.Equals(FirstLabel(a), FirstLabel(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Root "U:\" of a full path with a drive letter; null for a UNC path.</summary>
    private static string? DriveRootOf(string fullPath)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(fullPath));
        return string.IsNullOrEmpty(root) || IsUnc(root) ? null : root;
    }

    /// <summary>The UNC path Windows tells for the drive of the root ("U:\" → "U:"), or null.</summary>
    private static string? UncPathOfDrive(string root, IDriveLookup drives)
    {
        var path = drives.UncPathOf(root.TrimEnd('\\', '/'))?.Trim();
        return path is not null && IsUnc(path) && HostOf(path) is not null ? path : null;
    }

    /// <summary>Name of the server of a UNC path (\\server\share\… → server); null when it is empty.</summary>
    private static string? HostOf(string uncPath)
    {
        var host = uncPath.Replace('/', '\\').TrimStart('\\').Split('\\')[0].Trim();
        return host.Length == 0 ? null : host;
    }

    private static string HostName(string server)
    {
        var name = server.Trim();
        var at = name.IndexOf('@', StringComparison.Ordinal);
        return (at >= 0 ? name[..at] : name).TrimEnd('.');
    }

    private static bool IsIpAddress(string host) =>
        host.EndsWith(".ipv6-literal.net", StringComparison.OrdinalIgnoreCase)
        || ((host.Contains('.', StringComparison.Ordinal) || host.Contains(':', StringComparison.Ordinal)) && IPAddress.TryParse(host, out _));

    private static string FirstLabel(string host)
    {
        var dot = host.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? host : host[..dot];
    }

    private static bool IsUnc(string path) =>
        path.Length >= 2 && (path[0] is '\\' or '/') && (path[1] is '\\' or '/');

    /// <summary>The path is the folder itself or lies in it; both as <see cref="Normalize"/> gives them.</summary>
    internal static bool IsSameOrInside(string folder, string path)
    {
        if (string.Equals(folder, path, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
