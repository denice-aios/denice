// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The frames thread's wait on the test's fake clock: a wait not already woken is a delay of the interval on that clock, so
/// over a <see cref="PacingClock"/> it passes at once and moves the clock on, as the thread's 1 ms waits do in real time.
/// A test that proves what wakes the thread makes every wait last until it is woken (<see cref="UntilWoken"/>).
/// </summary>
internal sealed class ClockThreadWait(TimeProvider clock) : IThreadWait
{
    private volatile bool _untilWoken;

    /// <summary>Gets or sets a value indicating whether each wait lasts until it is woken, however long its interval.</summary>
    internal bool UntilWoken
    {
        get => _untilWoken;
        set => _untilWoken = value;
    }

    /// <inheritdoc />
    public void Wait(ManualResetEventSlim wake, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(wake);
        if (_untilWoken)
        {
            wake.Wait();
        }
        else if (!wake.IsSet)
        {
            Task.Delay(interval, clock).GetAwaiter().GetResult();
        }
    }
}
