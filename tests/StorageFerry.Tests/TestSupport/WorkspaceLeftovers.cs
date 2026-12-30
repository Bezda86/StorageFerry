// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using System.Diagnostics;
using StorageFerry.Tests.TestSupport;

[assembly: AssemblyFixture(typeof(WorkspaceLeftovers))]

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// The folders of the tests that could not be deleted at the end of their test, because something still had a file or a
/// folder in them open (docs/rozbor_m4c.md, 10). They are deleted after the last test, when nothing holds them any more, so no
/// folders stay in %TEMP%.
/// </summary>
public sealed class WorkspaceLeftovers : IDisposable
{
    private static readonly ConcurrentQueue<string> Folders = new();

    /// <summary>How long the last clean-up tries it.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    /// <summary>The folders that wait for the end of the tests.</summary>
    internal static IReadOnlyCollection<string> Waiting => Folders;

    internal static void Add(string folder) => Folders.Enqueue(folder);

    /// <summary>Deletes the folder with its content; false when something in it is open.</summary>
    internal static bool TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Tries to delete the folders until the time is up; returns those that are still open.</summary>
    internal static IReadOnlyList<string> DeleteAll(IEnumerable<string> folders, TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var left = folders.Where(folder => !TryDelete(folder)).ToList();
            if (left.Count == 0 || clock.Elapsed >= limit)
                return left;

            folders = left;
            Thread.Sleep(50);
        }
    }

    public void Dispose() => DeleteAll([.. Folders], Limit);
}
