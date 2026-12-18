// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The production thread wait (<see cref="IThreadWait"/>) with no time passing: a wait whose signal is already set, or whose
/// interval is zero, returns at once, and the signal is left for its owner to reset.
/// </summary>
public sealed class KernelThreadWaitTests
{
    [Fact]
    public void ASetSignalOrAZeroIntervalEndsTheWaitAtOnce()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IThreadWait wait = ServiceLookup.Get<IThreadWait>();
        using var wake = new ManualResetEventSlim(initialState: true);

        wait.Wait(wake, Timeout.InfiniteTimeSpan);
        wait.Wait(TimeSpan.Zero);

        wake.IsSet.Should().BeTrue("the caller owns the signal and resets it");
    }
}
