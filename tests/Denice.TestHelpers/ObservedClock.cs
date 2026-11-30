// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Time.Testing;

namespace Denice.TestHelpers;

/// <summary>
/// A fake clock that reports the due time of every timer it creates, so a test advances time by exactly what the code
/// under test asked for instead of stepping blind (stepping raced the supervisor on slower hosts).
/// </summary>
public sealed class ObservedClock : TimeProvider
{
    private readonly FakeTimeProvider _inner;
    private readonly ChannelWriter<TimeSpan> _timers;

    private ObservedClock(FakeTimeProvider inner, ChannelWriter<TimeSpan> timers)
    {
        _inner = inner;
        _timers = timers;
    }

    /// <inheritdoc />
    public override TimeZoneInfo LocalTimeZone => _inner.LocalTimeZone;

    /// <inheritdoc />
    public override long TimestampFrequency => _inner.TimestampFrequency;

    /// <summary>Wraps a fake clock.</summary>
    /// <param name="inner">The clock that owns time and timers.</param>
    /// <param name="timers">Receives each new timer's due time, after the timer exists.</param>
    /// <returns>The observing clock.</returns>
    public static ObservedClock Create(FakeTimeProvider inner, ChannelWriter<TimeSpan> timers) => new(inner, timers);

    /// <summary>
    /// Waits for the next timer reported on <paramref name="timers"/>, or for <paramref name="work"/> to end instead. Once
    /// the work has ended only a timer already reported counts, so a finished run that put no timer on the clock reads
    /// null rather than waiting.
    /// </summary>
    /// <param name="timers">The due times an <see cref="ObservedClock"/> or an <see cref="InstantWaitClock"/> reports.</param>
    /// <param name="work">The code under test, whose end stops the wait.</param>
    /// <returns>The next timer's due time, or null when the work ended without one.</returns>
    public static async Task<TimeSpan?> NextTimerAsync(ChannelReader<TimeSpan> timers, Task work)
    {
        ArgumentNullException.ThrowIfNull(timers);
        ArgumentNullException.ThrowIfNull(work);
        if (work.IsCompleted)
        {
            return timers.TryRead(out TimeSpan pending) ? pending : null;
        }

        Task<TimeSpan> timer = timers.ReadAsync().AsTask();
        return await Task.WhenAny(timer, work).ConfigureAwait(false) == timer ? await timer.ConfigureAwait(false) : null;
    }

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => _inner.GetUtcNow();

    /// <inheritdoc />
    public override long GetTimestamp() => _inner.GetTimestamp();

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ITimer timer = _inner.CreateTimer(callback, state, dueTime, period);
        _timers.TryWrite(dueTime);
        return timer;
    }
}
