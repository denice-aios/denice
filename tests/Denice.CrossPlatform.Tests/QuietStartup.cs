// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Engine;

namespace Denice.CrossPlatform.Tests;

/// <summary>The start's timeline for a desktop fixture that does not report its start: the real timeline, writing nowhere.</summary>
internal static class QuietStartup
{
    /// <summary>Creates a timeline counted from now on <paramref name="clock"/> whose lines are discarded.</summary>
    /// <param name="clock">The fixture's clock.</param>
    /// <returns>The timeline.</returns>
    internal static IStartupTimeline Create(TimeProvider clock) => StartupTimeline.Create(clock, clock.GetTimestamp(), _ => { });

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
        return StartupTimeline.Create(clock, clock.GetTimestamp(), _ => { }, () => showFinished.TrySetResult());
    }
}
