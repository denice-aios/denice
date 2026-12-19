// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Engine;

/// <summary>
/// The run's one clock for its output lines (<see cref="IRunClock"/>): it counts from its own start until
/// <see cref="CountFrom"/> gives the zero the run's startup lines count from. One per process, made only in the
/// assembly's Register method.
/// </summary>
internal sealed class RunClock : IRunClock
{
    private long _zero;

    /// <summary>
    /// Initializes a new instance of the <see cref="RunClock"/> class, counting from now. Made only in the assembly's
    /// Register method.
    /// </summary>
    internal RunClock() => _zero = ServiceLookup.Get<TimeProvider>().GetTimestamp();

    /// <inheritdoc />
    public long Milliseconds => MillisecondsAt(ServiceLookup.Get<TimeProvider>().GetTimestamp());

    /// <inheritdoc />
    public long MillisecondsAt(long timestamp) =>
        (long)ServiceLookup.Get<TimeProvider>().GetElapsedTime(Volatile.Read(ref _zero), timestamp).TotalMilliseconds;

    /// <summary>Counts from the run's zero, the one its startup lines count from.</summary>
    /// <param name="zero">The clock timestamp the run counts from.</param>
    internal void CountFrom(long zero) => Volatile.Write(ref _zero, zero);
}
