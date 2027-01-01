// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Audio;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// What the mixer reads of one DENICE IAudioClient (<see cref="WasapiRedirectedClient"/>): the <see cref="IMixerSource"/>
/// in the registered mixer while Chromium has the client started, mixed on the render thread, after which the client's
/// clock is stamped and Chromium's event signalled. The client writes its queue, start flag and event on Chromium's
/// threads; the render thread reads them and stamps the QPC time of each mixed cycle. It joins and leaves the mixer
/// itself (<see cref="MixerSource"/>).
/// </summary>
internal sealed class RedirectedClientSource : MixerSource
{
    private volatile bool _started;
    private long _counter;

    /// <summary>Initializes a new instance of the <see cref="RedirectedClientSource"/> class.</summary>
    internal RedirectedClientSource()
    {
    }

    /// <summary>Gets the client's queue.</summary>
    internal RedirectedRing Ring { get; } = new(IMixer.SampleRate * 2);

    /// <summary>Gets or sets a value indicating whether Chromium started the client.</summary>
    internal bool Started
    {
        get => _started;
        set => _started = value;
    }

    /// <summary>
    /// Gets or sets Chromium's event, signalled once per mixed cycle, or null before Chromium sets one; the client owns it
    /// and its handle is Chromium's.
    /// </summary>
    internal EventWaitHandle? Event { get; set; }

    /// <summary>Gets the QPC time, in 100 ns units, of the latest mixed cycle.</summary>
    internal long Counter => Interlocked.Read(ref _counter);

    /// <inheritdoc />
    public override void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        if (!Started)
        {
            return;
        }

        _ = Ring.MixInto(left, right);
        _ = Interlocked.Exchange(ref _counter, Counter100ns());
        Event?.Set();
    }

    // The QPC time in 100 ns units from the lookup's clock (on Windows its timestamps are QPC ticks).
    private static long Counter100ns()
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        return (long)(ulong)(clock.GetTimestamp() * (10_000_000.0 / clock.TimestampFrequency));
    }
}
