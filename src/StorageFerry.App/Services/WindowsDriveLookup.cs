// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.IO;
using System.Runtime.InteropServices;
using StorageFerry.Core.Models;

namespace StorageFerry.App.Services;

/// <summary>
/// Drive letters as Windows knows them (docs/rozbor_m1c.md, 3.1): the type of a drive from DriveInfo and the UNC path of
/// a network drive from WNetGetConnection – also for a remembered drive that is not connected now (code 1201 with the
/// path). Both read only the list of connections of Windows, the network is not touched (on the PC of the user under
/// 5 ms); WNetGetConnection is still waited for at most 2 s (CLAUDE.md, rule 6), then the path is unknown.
/// </summary>
public sealed class WindowsDriveLookup : IDriveLookup
{
    private const int NoError = 0;
    private const int ErrorConnectionUnavailable = 1201;
    private const int MaxPathLength = 1024;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    public DriveType TypeOf(string root) => new DriveInfo(root).DriveType;

    public string? UncPathOf(string drive)
    {
        var query = Task.Run(() => Query(drive));
        return query.Wait(Limit) ? query.Result : null;
    }

    private static string? Query(string drive)
    {
        var buffer = new char[MaxPathLength];
        var length = buffer.Length;
        var result = WNetGetConnection(drive, buffer, ref length);
        if (result is not (NoError or ErrorConnectionUnavailable))
            return null;

        var end = Array.IndexOf(buffer, '\0');
        var path = new string(buffer, 0, end < 0 ? buffer.Length : end);
        return path.Length == 0 ? null : path;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnection(string localName, [Out] char[] remoteName, ref int length);
}
