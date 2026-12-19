// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Audio;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// One redirected wave-out handle as the mixer holds it: plain state whose queue the registered
/// <see cref="WindowsRedirectedMixing"/> mixes; made by the registered <see cref="WaveOutSourceMaker"/>. The native owner
/// signals the handle's completion event after each write.
/// </summary>
internal sealed class WaveOutSource
{
    private readonly int _channels;
    private readonly int _bits;

    /// <summary>Initializes a new instance of the <see cref="WaveOutSource"/> class.</summary>
    /// <param name="channels">The handle's channel count.</param>
    /// <param name="bits">The handle's bits per sample.</param>
    internal WaveOutSource(int channels, int bits)
    {
        _channels = channels;
        _bits = bits;
        MixerHandle = new WaveOutMixerStream(this);
    }

    /// <summary>Gets the wave-out state's one handle in the mixer, which joins and leaves it.</summary>
    internal WaveOutMixerStream MixerHandle { get; }

    /// <summary>Gets the handle's queue.</summary>
    internal RedirectedRing Ring { get; } = new(IMixer.SampleRate * 2) { PrebufferFrames = 960 };

    /// <summary>Gets or sets a value indicating whether Chromium paused the handle.</summary>
    internal bool Paused { get; set; }

    /// <summary>Queues one written buffer and waits, on the lookup's clock, until the queue has room for about two more.</summary>
    /// <param name="data">The buffer's PCM bytes.</param>
    internal void Queue(ReadOnlySpan<byte> data)
    {
        TimeProvider time = ServiceLookup.Get<TimeProvider>();
        int frames = data.Length / (_channels * (_bits / 8));
        float[] left = new float[frames];
        float[] right = new float[frames];
        PcmFrames.ToStereo(data, _channels, floating: _bits != 16, left, right);
        _ = Ring.Write(left, right);
        long started = time.GetTimestamp();
        while (Ring.Pending > frames * 2L && time.GetElapsedTime(started) < TimeSpan.FromSeconds(2))
        {
            Task.Delay(TimeSpan.FromMilliseconds(1), time).GetAwaiter().GetResult();
        }
    }
}
