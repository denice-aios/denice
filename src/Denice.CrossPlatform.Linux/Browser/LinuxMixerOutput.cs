// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The Linux mixer output. With a PulseAudio-compatible server it is one 48 kHz float stereo playback stream on the
/// default sink, through the native library's own PulseAudio client (<see cref="IPulseClient"/>); each server write
/// request is one or more mixer cycles of at most <see cref="IMixer.MaximumCycleFrames"/> frames. When no server answers at start it plays
/// through the ALSA default device instead (<see cref="LinuxAlsaOutput"/>). Each start chooses again; a stopped output
/// starts again.
/// </summary>
internal sealed class LinuxMixerOutput : IMixerOutput, IPulsePlaybackSource
{
    // 48 kHz float stereo on the default sink: a 960-frame target, 240-frame requests, the rest the server's.
    private static readonly PulsePlayback MixPlayback = new(
        "DENICE browser mix",
        2,
        new PulseBufferLengths(uint.MaxValue, 960 * 8, uint.MaxValue, 240 * 8, uint.MaxValue),
        IMixer.MaximumCycleFrames);

    private readonly float[] _left = new float[IMixer.MaximumCycleFrames];
    private readonly float[] _right = new float[IMixer.MaximumCycleFrames];
    private IPulseConnection? _connection;
    private LinuxAlsaOutput? _device;
    private volatile bool _started;
    private Handle? _stream;
    private long _cycles;
    private long _pulseFrames;
    private long _pulseCaptureOrigin;
    private long _pulseCaptureThrough;

    /// <summary>Initializes a new instance of the <see cref="LinuxMixerOutput"/> class, with nothing open yet; made only
    /// in <see cref="Registration.Register"/>.</summary>
    internal LinuxMixerOutput()
    {
    }

    /// <summary>Observes the PCM filled for the PulseAudio server's own buffer.</summary>
    /// <param name="left">The rendered left channel.</param>
    /// <param name="right">The rendered right channel.</param>
    /// <param name="hostNanoseconds">The host timestamp when PulseAudio requested these samples.</param>
    internal delegate void PulseRenderObserver(ReadOnlySpan<float> left, ReadOnlySpan<float> right, long hostNanoseconds);

    /// <inheritdoc />
    /// <remarks>The ALSA device's whole-cycle writes, or the frames the PulseAudio server accepted from the stream.</remarks>
    public long AcceptedFrames => _device?.AcceptedFrames ?? (_stream is { } stream ? ServiceLookup.Get<IPulseClient>().AcceptedFrames(stream) : 0);

    /// <summary>Gets or sets the optional diagnostic observer for completed PulseAudio renders.</summary>
    internal PulseRenderObserver? ObservePulseRender { get; set; }

    /// <summary>Gets the cycles rendered so far.</summary>
    internal long Cycles => Interlocked.Read(ref _cycles);

    /// <inheritdoc />
    public void Open(IMixerRender render, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(clock);
        if (_started)
        {
            throw new InvalidOperationException("The browser audio output has already started.");
        }

        _pulseFrames = 0;
        _started = true;
        _ = Interlocked.Exchange(ref _cycles, 0);
        IPulseClient pulse = ServiceLookup.Get<IPulseClient>();
        _connection = pulse.Connect("DENICE browser audio", clock);
        if (_connection is null)
        {
            _device = new LinuxAlsaOutput();
            _device.Start(render, clock);
            return;
        }

        _stream = pulse.OpenPlayback(_connection, MixPlayback, this, clock);
        MixerOutputStart.WaitForFirstCycle(() => Cycles, clock);
        ServiceLookup.Get<IAudioTrace>().Note("DENICE mixer output: libpulse playback stream on the default sink, 48 kHz float stereo");
    }

    /// <inheritdoc />
    public void Close() => Dispose();

    /// <inheritdoc />
    public void Dispose()
    {
        _device?.Dispose();
        _device = null;
        if (_connection is not null)
        {
            // The stream is closed before the output stops, so no write request reaches a stopped output.
            IPulseClient pulse = ServiceLookup.Get<IPulseClient>();
            if (_stream is not null)
            {
                pulse.CloseStream(_stream);
            }

            _connection.Dispose();
            _connection = null;
            _stream = null;
        }

        _started = false;
    }

    /// <inheritdoc />
    public bool Failed(Exception failure)
    {
        // A write request's failure, on the libpulse mainloop thread: recorded for the main thread on the registered mixer
        // core's recorder, which BrowserMixer hands to Open as the render.
        return ServiceLookup.Get<IMixer>().RecordFailure(CallbackSites.MixerRender, failure);
    }

    /// <inheritdoc />
    public void Fill(Span<float> interleaved)
    {
        if (!_started)
        {
            interleaved.Clear();
            return;
        }

        // One mixer cycle, on the libpulse mainloop thread; the clock is the run's clock from the lookup.
        _ = Interlocked.Increment(ref _cycles);
        IMixer render = ServiceLookup.Get<IMixer>();
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();

        int chunk = Math.Min(interleaved.Length / 2, IMixer.MaximumCycleFrames);
        long host = FrameClock.Nanoseconds(clock.GetTimestamp(), clock.TimestampFrequency);
        if (_pulseFrames == 0)
        {
            _pulseCaptureOrigin = host;
            _pulseCaptureThrough = host;
        }

        // PulseAudio requests consecutive frames and can request several chunks at once. The recording taps that
        // sample sequence before submission to the sink. Schedule each chunk on the same continuous sample clock.
        long capture = _pulseCaptureThrough;
        _pulseFrames += chunk;
        _pulseCaptureThrough = _pulseCaptureOrigin + FrameClock.Nanoseconds(_pulseFrames, IMixer.SampleRate);
        Span<float> left = _left.AsSpan(0, chunk);
        Span<float> right = _right.AsSpan(0, chunk);
        render.RenderCycle(left, right, host, capture, _pulseCaptureThrough);
        ObservePulseRender?.Invoke(left, right, host);
        for (int frame = 0; frame < chunk; frame++)
        {
            interleaved[2 * frame] = _left[frame];
            interleaved[(2 * frame) + 1] = _right[frame];
        }
    }
}
