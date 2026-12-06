// Copyright (c) Denice.ai. All rights reserved.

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
    public void MixInto(MixerSource source, Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        switch (source)
        {
            case RedirectedClientSource client:
                if (!client.Started)
                {
                    return;
                }

                _ = client.Ring.MixInto(left, right);
                client.Stamp((long)ComNative.Counter100ns());
                client.Event?.Set();
                break;
            case WaveOutSource wave:
                if (!wave.Paused)
                {
                    _ = wave.Ring.MixInto(left, right);
                }

                break;
            default:
                throw new ArgumentException("Windows mixes only its own redirected streams.", nameof(source));
        }
    }
}
