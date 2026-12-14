// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Audio;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// What the mixer reads of one DENICE IAudioClient (<see cref="WasapiRedirectedClient"/>): plain state, registered with
/// the mixer core while Chromium has the client started and mixed by the registered <see cref="WindowsRedirectedMixing"/>
/// on the render thread. The client
/// writes its queue, start flag and event on Chromium's threads; the render thread reads them and stamps the QPC time of
/// each mixed cycle.
/// </summary>
internal sealed class RedirectedClientSource
{
    private volatile bool _started;
    private long _counter;

    /// <summary>Initializes a new instance of the <see cref="RedirectedClientSource"/> class, with its one mixer handle.</summary>
    internal RedirectedClientSource() => MixerHandle = new WasapiMixerStream(this);

    /// <summary>Gets the client's one handle in the mixer, which joins and leaves it.</summary>
    internal WasapiMixerStream MixerHandle { get; }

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

    /// <summary>Records the QPC time of a mixed cycle.</summary>
    /// <param name="counter">The time, in 100 ns units.</param>
    internal void Stamp(long counter) => Interlocked.Exchange(ref _counter, counter);
}
