// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Time.Testing;

namespace Denice.TestHelpers;

/// <summary>
/// A fake clock on which a short wait ends at once while time stands still, for unit tests whose code under test paces
/// itself with short delays while another thread works (a 1 ms poll for a render thread's first cycle, a lock retry, a
/// device period). Time never moves unless the test advances <see cref="Time"/>, so a deadline the code measures on the
/// clock (give up after three seconds) can never pass by itself: the result no longer depends on how fast the host runs
/// the other thread, only on what that thread does. A wait longer than <see cref="InstantLimit"/> is a timeout or a guard
/// and stays on the fake clock until the test moves it. Every wait's due time is reported on <see cref="Waits"/>, so a
/// test can tell when the code under test has started waiting. Like a host's performance counter, its timestamps count
/// from boot (an hour before the clock was created) rather than from the fake calendar's year 2000, so code that turns
/// a timestamp into host nanoseconds stays far from overflow and gets a positive stamp, as on a real host.
/// </summary>
public sealed class InstantWaitClock : TimeProvider
{
    /// <summary>The longest one-shot wait that ends at once.</summary>
    public static readonly TimeSpan InstantLimit = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan Uptime = TimeSpan.FromHours(1);

    private readonly Channel<TimeSpan> _waits = Channel.CreateUnbounded<TimeSpan>();

    private readonly long _boot;

    private InstantWaitClock(FakeTimeProvider time)
    {
        Time = time;
        _boot = time.GetTimestamp() - (long)(Uptime.TotalSeconds * time.TimestampFrequency);
    }

    /// <summary>Gets the fake clock that owns the time and every wait longer than <see cref="InstantLimit"/>.</summary>
    public FakeTimeProvider Time { get; }

    /// <summary>Gets the due time of every wait put on the clock, reported once the wait exists.</summary>
    public ChannelReader<TimeSpan> Waits => _waits.Reader;

    /// <inheritdoc />
    public override TimeZoneInfo LocalTimeZone => Time.LocalTimeZone;

    /// <inheritdoc />
    public override long TimestampFrequency => Time.TimestampFrequency;

    /// <summary>Creates a clock over a new fake clock.</summary>
    /// <returns>The clock.</returns>
    public static InstantWaitClock Create() => new(new FakeTimeProvider());

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Time.GetUtcNow();

    /// <inheritdoc />
    public override long GetTimestamp() => Time.GetTimestamp() - _boot;

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        bool oneShot = period == Timeout.InfiniteTimeSpan || period == TimeSpan.Zero;
        ITimer timer = oneShot && dueTime >= TimeSpan.Zero && dueTime <= InstantLimit
            ? InstantTimer.Start(callback, state)
            : Time.CreateTimer(callback, state, dueTime, period);
        _ = _waits.Writer.TryWrite(dueTime);
        return timer;
    }

    /// <summary>A one-shot wait that ends at once: its callback runs on the thread pool unless it is disposed first.</summary>
    private sealed class InstantTimer : ITimer
    {
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private int _done;

        private InstantTimer(TimerCallback callback, object? state)
        {
            _callback = callback;
            _state = state;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose() => Interlocked.Exchange(ref _done, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        internal static InstantTimer Start(TimerCallback callback, object? state)
        {
            var timer = new InstantTimer(callback, state);
            _ = ThreadPool.QueueUserWorkItem(static pending => pending.Fire(), timer, preferLocal: false);
            return timer;
        }

        private void Fire()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                _callback(_state);
            }
        }
    }
}
