// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.Extensions.Time.Testing;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A fake clock for loops that pace themselves with short delays on the main thread (a 1 ms pump delay, for example):
/// every timer due within <see cref="PacingLimit"/> fires at once by advancing virtual time by its due time, so a loop
/// that delays and re-checks its deadline runs through minutes of virtual time in milliseconds of real time. A longer
/// timer (a timeout) fires only when the test advances the clock, and <see cref="TimeoutArmed"/> tells the test it exists.
/// </summary>
internal sealed class PacingClock : FakeTimeProvider, IDisposable
{
    /// <summary>The longest delay treated as pacing.</summary>
    internal static readonly TimeSpan PacingLimit = TimeSpan.FromSeconds(1);

    /// <summary>Gets an event set once a timer longer than <see cref="PacingLimit"/> has been created.</summary>
    internal ManualResetEventSlim TimeoutArmed { get; } = new();

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ITimer timer = base.CreateTimer(callback, state, dueTime, period);
        if (dueTime > PacingLimit && dueTime != Timeout.InfiniteTimeSpan)
        {
            TimeoutArmed.Set();
        }
        else if (dueTime > TimeSpan.Zero)
        {
            Advance(dueTime);
        }

        return timer;
    }

    /// <inheritdoc />
    public void Dispose() => TimeoutArmed.Dispose();
}
