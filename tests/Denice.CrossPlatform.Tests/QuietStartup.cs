// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Engine;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>The start's timeline for a desktop fixture that does not report its start: the real timeline, writing nowhere.</summary>
internal static class QuietStartup
{
    /// <summary>
    /// Keeps the timeline offline for a recorder that must fail before startup. The fresh platform already registers
    /// the online source and mixer output, so the fixture overrides them in a separate layer above it.
    /// </summary>
    /// <returns>The fixture layer, disposed before its platform.</returns>
    internal static TestLayer BeforeRecording() =>
        TestLookup.Begin(Unfaked.Production).Use(FakeStartupOnline.Create(new StartupOnlineSwitch()));

    /// <summary>
    /// Creates a timeline counted from now on <paramref name="clock"/> whose lines are discarded. The timeline reads the
    /// time from the lookup's clock as it records, so the test's layer uses the same <paramref name="clock"/>.
    /// </summary>
    /// <param name="clock">The fixture's clock.</param>
    /// <returns>The timeline.</returns>
    internal static IStartupTimeline Create(TimeProvider clock) => new StartupTimeline(clock.GetTimestamp(), _ => { }, () => { });

    /// <summary>
    /// Creates a timeline counted from now on <paramref name="clock"/> whose lines are discarded, and whose boot show's end
    /// completes <paramref name="showFinished"/>: a fixture that measures the mix starts its own sounds after it, so the
    /// show's sound is not in what it measures.
    /// </summary>
    /// <param name="clock">The fixture's clock.</param>
    /// <param name="showFinished">Completed when the boot show finishes.</param>
    /// <returns>The timeline.</returns>
    internal static IStartupTimeline Create(TimeProvider clock, TaskCompletionSource showFinished)
    {
        ArgumentNullException.ThrowIfNull(showFinished);
        return new StartupTimeline(clock.GetTimestamp(), _ => { }, () => showFinished.TrySetResult());
    }
}
