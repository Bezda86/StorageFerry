// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using System.Diagnostics;
using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>One round of checks of folders: the root of a path is checked once (CLAUDE.md, rule 6).</summary>
public sealed class ReachabilityCacheTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly ConcurrentQueue<string> _checked = new();

    public void Dispose() => _ws.Dispose();

    [Fact]
    public async Task RealFolders_ExistOrAreMissing()
    {
        var cache = new ReachabilityCache(TimeSpan.FromSeconds(5));

        Assert.Equal(DirectoryState.Exists, await cache.ProbeAsync(_ws.Pc));
        Assert.Equal(DirectoryState.Missing, await cache.ProbeAsync(Path.Combine(_ws.Pc, "UKÁZKA 1", "Aktuální")));
        Assert.True(await cache.IsRootReachableAsync(_ws.Pc));
    }

    [Fact]
    public async Task RootIsCheckedOnceForAllFolders()
    {
        var cache = Counting(path => path.StartsWith(@"\\server\Sklep", StringComparison.OrdinalIgnoreCase));

        await cache.ProbeAsync(@"\\server\Sklep\UKÁZKA 1");
        await cache.ProbeAsync(@"\\server\Sklep\UKÁZKA 1\Záloha");
        await cache.ProbeAsync(@"\\SERVER\sklep\Kancelář");

        Assert.Equal(1, _checked.Count(path => path == @"\\server\Sklep"));
    }

    [Fact]
    public async Task UnreachableRoot_MakesAllFoldersUnavailableAfterOneWait()
    {
        using var release = new ManualResetEventSlim();
        var cache = new ReachabilityCache(TimeSpan.FromMilliseconds(200), path =>
        {
            _checked.Enqueue(path);
            release.Wait(TimeSpan.FromSeconds(30));
            return true;
        });
        var stopwatch = Stopwatch.StartNew();

        var states = await Task.WhenAll(
            cache.ProbeAsync(@"\\server\Sklep\UKÁZKA 1"),
            cache.ProbeAsync(@"\\server\Sklep\UKÁZKA 1\Záloha"),
            cache.ProbeAsync(@"\\server\Sklep\Kancelář"));

        stopwatch.Stop();
        release.Set();
        Assert.All(states, state => Assert.Equal(DirectoryState.Unavailable, state));
        Assert.Equal(new[] { @"\\server\Sklep" }, _checked);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"The round waited {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task ReachableRootMissingFolder_IsMissing()
    {
        var cache = Counting(path => path == @"\\server\Sklep");

        Assert.Equal(DirectoryState.Missing, await cache.ProbeAsync(@"\\server\Sklep\UKÁZKA 1"));
    }

    [Fact]
    public async Task RootItself_ExistsWithoutSecondCheck()
    {
        var cache = Counting(path => path is @"D:\" or @"\\server\Sklep");

        Assert.Equal(DirectoryState.Exists, await cache.ProbeAsync(@"D:\"));
        Assert.Equal(DirectoryState.Exists, await cache.ProbeAsync(@"\\server\Sklep\"));
        Assert.Equal(2, _checked.Count);
    }

    [Fact]
    public async Task DifferentRoots_AreCheckedSeparately()
    {
        var cache = Counting(path => path is @"D:\" or @"D:\Úkoly");

        Assert.Equal(DirectoryState.Exists, await cache.ProbeAsync(@"D:\Úkoly"));
        Assert.Equal(DirectoryState.Unavailable, await cache.ProbeAsync(@"\\NAS\Kopie\UKÁZKA 1"));
        Assert.Equal(new[] { @"D:\", @"D:\Úkoly", @"\\NAS\Kopie" }, _checked);
    }

    private ReachabilityCache Counting(Func<string, bool> exists) =>
        new(TimeSpan.FromSeconds(5), path =>
        {
            _checked.Enqueue(path);
            return exists(path);
        });
}
