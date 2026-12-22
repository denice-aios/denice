// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The boot show's end for a fixture that measures the mix: the show has finished (the start timeline's show-finished) and
/// the mixer has played every frame of the show's sound, which can outlast the show by a few frames. The fixtures' sounds
/// start after it, so the show's sound is not in what they measure; it is what their <c>boot-audio-ended</c> task waits for.
/// </summary>
internal static class BootAudio
{
    /// <summary>The longest the boot show may take to be over.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>Gets whether the boot show is over: it finished and its sound has played out.</summary>
    /// <param name="showFinished">Completed when the boot show finishes.</param>
    /// <returns>Whether it is over.</returns>
    internal static bool Over(Task showFinished)
    {
        ArgumentNullException.ThrowIfNull(showFinished);
        return showFinished.IsCompletedSuccessfully && ServiceLookup.Get<MixerCore>().HostSoundsPlayed;
    }

    /// <summary>Waits until the boot show is over, checking every 10 ms for at most 30 s.</summary>
    /// <param name="over">Whether the boot show is over (<see cref="Over"/>).</param>
    /// <param name="clock">The fixture's clock.</param>
    /// <returns>A task that completes once it is over.</returns>
    /// <exception cref="TimeoutException">The boot show was not over within 30 s.</exception>
    internal static async Task WhenOverAsync(Func<bool> over, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(over);
        ArgumentNullException.ThrowIfNull(clock);
        long started = clock.GetTimestamp();
        while (!over())
        {
            if (clock.GetElapsedTime(started) > Limit)
            {
                throw new TimeoutException("The boot show did not finish within 30 s.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10), clock).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Observes the boot show's end for a fixture's <c>boot-audio-ended</c> task: completes, with the clock's timestamp at
    /// the moment it saw the end, once the show has finished and its sound has played out.
    /// </summary>
    /// <param name="showFinished">Completed when the boot show finishes.</param>
    /// <param name="clock">The fixture's clock.</param>
    /// <returns>The clock's timestamp the end was seen at.</returns>
    internal static Task<long> EndedAsync(Task showFinished, TimeProvider clock) => Task.Run(async () =>
    {
        await WhenOverAsync(() => Over(showFinished), clock).ConfigureAwait(false);
        return clock.GetTimestamp();
    });
}
