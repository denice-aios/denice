// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>A test run clock over a test's clock: it counts from the moment it was made.</summary>
public sealed class TestRunClock : IRunClock
{
    private readonly TimeProvider _time;
    private readonly long _zero;

    private TestRunClock(TimeProvider time)
    {
        _time = time;
        _zero = time.GetTimestamp();
    }

    /// <inheritdoc />
    public long Milliseconds => MillisecondsAt(_time.GetTimestamp());

    /// <summary>Creates a run clock that counts from now on <paramref name="time"/>.</summary>
    /// <param name="time">The test's clock.</param>
    /// <returns>The run clock.</returns>
    public static IRunClock Create(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return new TestRunClock(time);
    }

    /// <inheritdoc />
    public long MillisecondsAt(long timestamp) => (long)_time.GetElapsedTime(_zero, timestamp).TotalMilliseconds;
}
