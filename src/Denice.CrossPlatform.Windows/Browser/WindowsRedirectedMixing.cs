// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// How Windows mixes its redirected browser streams, registered once per process: a started DENICE IAudioClient's queue
/// (<see cref="RedirectedClientSource"/>), after which the client's clock is stamped and Chromium's event signalled, and an
/// unpaused wave-out handle's queue (<see cref="WaveOutSource"/>). It holds nothing; it runs on the mixer's render thread.
/// </summary>
internal sealed class WindowsRedirectedMixing : IRedirectedSource
{
    /// <summary>Initializes a new instance of the <see cref="WindowsRedirectedMixing"/> class.</summary>
    internal WindowsRedirectedMixing()
    {
    }

    /// <inheritdoc />
    [AllocationFree]
    public void MixInto(Handle source, Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        if (source is WasapiMixerStream { Value: var client })
        {
            if (!client.Started)
            {
                return;
            }

            _ = client.Ring.MixInto(left, right);
            client.Stamp(Counter100ns());
            client.Event?.Set();
        }
        else if (source is WaveOutMixerStream { Value: var wave })
        {
            if (!wave.Paused)
            {
                _ = wave.Ring.MixInto(left, right);
            }
        }
        else
        {
            throw new ArgumentException("Windows mixes only its own redirected streams.", nameof(source));
        }
    }

    // The QPC time in 100 ns units from the lookup's clock (on Windows its timestamps are QPC ticks).
    private static long Counter100ns()
    {
        TimeProvider clock = ServiceLookup.Remembered<TimeProvider>();
        return (long)(ulong)(clock.GetTimestamp() * (10_000_000.0 / clock.TimestampFrequency));
    }
}
