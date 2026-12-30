// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Lock of the single instance. Each test has its own name, so the lock of a running StorageFerry is never touched.
/// A mutex belongs to a thread, so the "other instance" is always another thread.
/// </summary>
public sealed class SingleInstanceLockTests
{
    private readonly string _name = @"Local\StorageFerry.Tests." + Guid.NewGuid().ToString("N");

    [Fact]
    public void SecondLock_WhileFirstIsHeld_Fails()
    {
        using var first = SingleInstanceLock.TryAcquire(_name, TimeSpan.Zero);

        var second = OnOtherThread(() =>
        {
            using var other = SingleInstanceLock.TryAcquire(_name, TimeSpan.Zero);
            return other is not null;
        });

        Assert.NotNull(first);
        Assert.False(second);
    }

    [Fact]
    public void WaitingLock_GetsItWhenFirstIsReleased()
    {
        var first = SingleInstanceLock.TryAcquire(_name, TimeSpan.Zero);
        Assert.NotNull(first);
        var waiting = new ManualResetEventSlim();
        var acquired = false;

        var thread = new Thread(() =>
        {
            waiting.Set();
            using var restarted = SingleInstanceLock.TryAcquire(_name, TimeSpan.FromSeconds(20));
            acquired = restarted is not null;
        });
        thread.Start();
        waiting.Wait(TestContext.Current.CancellationToken);
        Thread.Sleep(200);
        first.Dispose();
        thread.Join();

        Assert.True(acquired);
    }

    [Fact]
    public void LockOfInstanceThatEndedWithoutReleasing_IsTaken()
    {
        var thread = new Thread(() => SingleInstanceLock.TryAcquire(_name, TimeSpan.Zero));
        thread.Start();
        thread.Join();

        // Join may return a moment before Windows marks the mutex of the ended thread as abandoned: wait a little.
        using var next = SingleInstanceLock.TryAcquire(_name, TimeSpan.FromSeconds(5));

        Assert.NotNull(next);
    }

    [Fact]
    public void ReleasedLock_IsFreeForOthers()
    {
        SingleInstanceLock.TryAcquire(_name, TimeSpan.Zero)!.Dispose();

        var other = OnOtherThread(() =>
        {
            using var next = SingleInstanceLock.TryAcquire(_name, TimeSpan.Zero);
            return next is not null;
        });

        Assert.True(other);
    }

    private static T OnOtherThread<T>(Func<T> action)
    {
        T result = default!;
        var thread = new Thread(() => result = action());
        thread.Start();
        thread.Join();
        return result;
    }
}
