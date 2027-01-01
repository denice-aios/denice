// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The production thread wait (<see cref="IThreadWait"/>): it ends when its signal is set, whether before the wait or by
/// another thread while it waits with no limit, and it ends when its interval runs out (a zero interval, so no time
/// passes); the signal is always left for its owner to reset. The production wait takes no clock, so no test waits out a
/// real interval.
/// </summary>
public sealed class KernelThreadWaitTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public void ASetSignalEndsTheWaitAtOnce()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IThreadWait wait = ServiceLookup.Get<IThreadWait>();
        using var wake = new ManualResetEventSlim(initialState: true);

        wait.Wait(wake, Timeout.InfiniteTimeSpan);

        wake.IsSet.Should().BeTrue("the caller owns the signal and resets it");
    }

    [Fact]
    public void AnotherThreadSettingTheSignalWakesAWaitWithNoLimit()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IThreadWait wait = ServiceLookup.Get<IThreadWait>();
        using var wake = new ManualResetEventSlim();
        using var waiting = new ManualResetEventSlim();
        var waiter = new Thread(() =>
        {
            waiting.Set();
            wait.Wait(wake, Timeout.InfiniteTimeSpan);
        });
        waiter.Start();
        waiting.Wait();

        wake.Set();

        SpinWait.SpinUntil(() => !waiter.IsAlive, Patience).Should().BeTrue("the signal set on this thread ends the other thread's wait");
    }

    [Fact]
    public void AWaitWhoseIntervalRunsOutEndsWithTheSignalUnset()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IThreadWait wait = ServiceLookup.Get<IThreadWait>();
        using var wake = new ManualResetEventSlim();

        wait.Wait(wake, TimeSpan.Zero);

        wake.IsSet.Should().BeFalse("the wait timed out; nothing set the signal");
    }
}
