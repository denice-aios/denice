// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The run's one clock for its output lines: milliseconds from the zero the run's startup lines count from, so status,
/// diagnostics step, orb and recording lines line up with <c>startup event=... ms=...</c>. Thread-safe. One owner,
/// registered once.
/// </summary>
public interface IRunClock
{
    /// <summary>Gets the milliseconds from the run's zero to now.</summary>
    long Milliseconds { get; }

    /// <summary>The milliseconds from the run's zero to a moment the clock (<see cref="System.TimeProvider"/>) gave.</summary>
    /// <param name="timestamp">The clock's timestamp for the moment.</param>
    /// <returns>The milliseconds.</returns>
    long MillisecondsAt(long timestamp);
}
