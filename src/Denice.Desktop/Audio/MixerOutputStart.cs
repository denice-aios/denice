// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>The start wait every <see cref="IMixerOutput"/> shares: return after the first render cycle, or fail after three seconds.</summary>
public static class MixerOutputStart
{
    private const string NoCallback = "The audio output produced no render callback within three seconds";

    /// <summary>Waits until the output's cycle count is above zero.</summary>
    /// <param name="cycles">Reads the output's completed cycles.</param>
    /// <param name="clock">The injected clock that bounds the wait.</param>
    public static void WaitForFirstCycle(Func<long> cycles, TimeProvider clock) => Wait(cycles, clock, () => NoCallback + ".");

    /// <summary>Waits until the output's cycle count is above zero; a timeout's message ends with the output's own account of why.</summary>
    /// <param name="cycles">Reads the output's completed cycles.</param>
    /// <param name="clock">The injected clock that bounds the wait.</param>
    /// <param name="cause">Describes, when the wait gives up, what the output had done so far: a sentence ending with a period.</param>
    public static void WaitForFirstCycle(Func<long> cycles, TimeProvider clock, Func<string> cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        Wait(cycles, clock, () => NoCallback + ": " + cause());
    }

    private static void Wait(Func<long> cycles, TimeProvider clock, Func<string> message)
    {
        ArgumentNullException.ThrowIfNull(cycles);
        ArgumentNullException.ThrowIfNull(clock);
        long started = clock.GetTimestamp();
        while (cycles() == 0)
        {
            if (clock.GetElapsedTime(started) > TimeSpan.FromSeconds(3))
            {
                throw new InvalidOperationException(message());
            }

            Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
        }
    }
}
