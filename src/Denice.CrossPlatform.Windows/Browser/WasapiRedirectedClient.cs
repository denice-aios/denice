// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Audio;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The mixer side of one DENICE IAudioClient a wrapped render endpoint activates for Chromium
/// (<see cref="IRedirectedRenderClient"/>; the native COM object answers Chromium's calls). It accepts mixable formats at
/// the mixer's rate, holds at least 40 ms, reports frames not yet mixed as padding and queues what Chromium releases for
/// the mixer as planar stereo. Its clock reports frames mixed since the last Reset against the QPC time of the latest cycle: as WASAPI
/// documents, Reset "resets the audio clock stream position to 0". Chromium re-seeds its written-frame count at every Start
/// and takes the output delay as written minus played, so a position that kept counting across Reset made that delay zero
/// and let the page's output clock run ahead of the mix (run 46174966091). It is made by the registered
/// <see cref="RedirectedClientMaker"/>; it reaches the started mixer core and the redirection probe through the lookup, and
/// names itself to the probe by its queue. What the mixer reads of it is its <see cref="RedirectedClientSource"/>, which the
/// registered <see cref="WindowsRedirectedMixing"/> mixes: it joins the mixer core when Chromium starts it and leaves when
/// Chromium stops it (Chromium 156 pools its streams, stopping and starting the same client, and closes idle ones after
/// 5 s without a final release the mix can see), as the macOS redirection joins and leaves; disposing it leaves too.
/// </summary>
internal sealed class WasapiRedirectedClient : IRedirectedRenderClient
{
    private const int MinimumBufferFrames = IMixer.SampleRate / 25;
    private readonly RedirectedClientSource _source = new();
    private int _bufferFrames;
    private int _channels;
    private bool _floating;
    private float[] _left = [];
    private float[] _right = [];
    private long _positionBase;

    /// <summary>Initializes a new instance of the <see cref="WasapiRedirectedClient"/> class.</summary>
    /// <param name="device">The endpoint id Chromium asked for.</param>
    internal WasapiRedirectedClient(string device) => ServiceLookup.Get<IWindowsRedirectionProbe>().OnClientCreated(device, _source.Ring);

    private RedirectedRing Ring => _source.Ring;

    /// <inheritdoc />
    public bool Accepts(WaveFormat format) => format.IsMixable(IMixer.SampleRate);

    /// <inheritdoc />
    public int Initialize(WaveFormat format, long bufferDuration)
    {
        // At least 40 ms: Chromium refills in whole 10 ms packets only when one fits, and a mixer clock that wakes coarsely
        // (about 15.6 ms on a default Windows timer) renders two or three 5 ms cycles at once. A 20 ms buffer could not hold
        // that burst plus the unfillable part of a packet and underran (run 46103627848); 40 ms absorbs it.
        _bufferFrames = (int)Math.Clamp(bufferDuration * IMixer.SampleRate / 10_000_000, MinimumBufferFrames, IMixer.SampleRate);
        Ring.PrebufferFrames = MinimumBufferFrames / 2;
        _channels = format.Channels;
        _floating = format.Floating;
        _left = new float[_bufferFrames];
        _right = new float[_bufferFrames];
        return _bufferFrames;
    }

    /// <inheritdoc />
    public int Padding() => (int)Math.Min(Ring.Pending, _bufferFrames);

    /// <inheritdoc />
    public void SetPlaying(bool playing)
    {
        if (playing)
        {
            // Joins the mix only while started: Chromium pools its streams and stops and starts the same client again, and
            // never lets the mix know when it drops its last reference.
            _ = ServiceLookup.Get<IMixer>().Register(_source.MixerHandle);
            _source.Started = true;
            return;
        }

        // Leaving waits out a mix in progress, so no cycle signals the event after Stop returns.
        _source.Started = false;
        ServiceLookup.Get<IMixer>().Unregister(_source.MixerHandle);
        ServiceLookup.Get<IWindowsRedirectionProbe>().OnClientStopped(Ring);
    }

    /// <inheritdoc />
    public void Reset()
    {
        ServiceLookup.Get<IWindowsRedirectionProbe>().OnClientReset(Ring);
        Ring.RequestFlush();

        // Chromium resets only a stopped stream, so nothing is mixed while the base moves.
        Interlocked.Exchange(ref _positionBase, Ring.Mixed);
    }

    /// <inheritdoc />
    public void UseEvent(Func<EventWaitHandle>? open)
    {
        // The new event is in place before the old one is disposed, so the mixer never signals a disposed event.
        EventWaitHandle? previous = _source.Event;
        _source.Event = open?.Invoke();
        previous?.Dispose();
    }

    /// <inheritdoc />
    public void Submit(ReadOnlySpan<byte> interleaved, int frames)
    {
        Span<float> left = _left.AsSpan(0, frames);
        Span<float> right = _right.AsSpan(0, frames);
        if (interleaved.IsEmpty)
        {
            left.Clear();
            right.Clear();
        }
        else
        {
            PcmFrames.ToStereo(interleaved, _channels, _floating, left, right);
        }

        ServiceLookup.Get<IWindowsRedirectionProbe>().OnClientReleased(Ring, left, right);
        _ = Ring.Write(left, right);
    }

    /// <inheritdoc />
    public ClientPosition Position()
    {
        long mixed = Ring.Mixed - Interlocked.Read(ref _positionBase);
        long counter = _source.Counter;
        ServiceLookup.Get<IWindowsRedirectionProbe>().OnClientPosition(Ring, mixed, counter);
        return new ClientPosition(mixed, counter);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        ServiceLookup.Get<IMixer>().Unregister(_source.MixerHandle);
        EventWaitHandle? wake = _source.Event;
        _source.Event = null;
        wake?.Dispose();
    }
}
