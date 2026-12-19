// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Audio;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// One redirected wave-out handle as the mixer holds it: the <see cref="IMixerSource"/> whose queue the registered mixer
/// mixes while the handle is not paused; made by the registered <see cref="WaveOutSourceMaker"/>. The native owner signals
/// the handle's completion event after each write. It joins and leaves the mixer itself, and its Dispose leaves it if it
/// is still in.
/// </summary>
internal sealed class WaveOutSource : IMixerSource, IDisposable
{
    private readonly int _channels;
    private readonly int _bits;
    private IMixerClaim? _claim;

    /// <summary>Initializes a new instance of the <see cref="WaveOutSource"/> class.</summary>
    /// <param name="channels">The handle's channel count.</param>
    /// <param name="bits">The handle's bits per sample.</param>
    internal WaveOutSource(int channels, int bits)
    {
        _channels = channels;
        _bits = bits;
    }

    /// <summary>Gets the handle's queue.</summary>
    internal RedirectedRing Ring { get; } = new(IMixer.SampleRate * 2) { PrebufferFrames = 960 };

    /// <summary>Gets or sets a value indicating whether Chromium paused the handle.</summary>
    internal bool Paused { get; set; }

    /// <inheritdoc />
    public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        if (!Paused)
        {
            _ = Ring.MixInto(left, right);
        }
    }

    /// <inheritdoc />
    public void Dispose() => Leave();

    /// <summary>Joins the registered mixer; joining while joined changes nothing.</summary>
    internal void Join() => Volatile.Write(ref _claim, ServiceLookup.Get<IMixer>().Register(this));

    /// <summary>
    /// Leaves the registered mixer, returning only when the render thread is not inside this handle's mix and can never
    /// enter it again; leaving a handle that is not in changes nothing.
    /// </summary>
    internal void Leave()
    {
        if (Interlocked.Exchange(ref _claim, null) is not null)
        {
            ServiceLookup.Get<IMixer>().Unregister(this);
        }
    }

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
