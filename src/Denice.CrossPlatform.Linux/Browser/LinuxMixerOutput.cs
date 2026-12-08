// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The Linux mixer output. With a PulseAudio-compatible server it is one 48 kHz float stereo playback stream on the
/// default sink, through DENICE's own libpulse imports and threaded mainloop; each server write request is one or more
/// mixer cycles of at most <see cref="MixerCore.MaximumCycleFrames"/> frames. When no server answers at start it plays
/// through the ALSA default device instead (<see cref="LinuxAlsaOutput"/>). Each start chooses again; a stopped output
/// starts again.
/// </summary>
internal sealed class LinuxMixerOutput : IMixerOutput, IPulseStreamWriter
{
    private const int FrameBytes = 2 * sizeof(float);
    private readonly float[] _left = new float[MixerCore.MaximumCycleFrames];
    private readonly float[] _right = new float[MixerCore.MaximumCycleFrames];
    private PulseConnection? _connection;
    private LinuxAlsaOutput? _device;
    private volatile bool _started;
    private nint _stream;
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
    /// <param name="hostNanoseconds">The host timestamp passed to the mixer.</param>
    internal delegate void PulseRenderObserver(ReadOnlySpan<float> left, ReadOnlySpan<float> right, long hostNanoseconds);

    /// <summary>Gets or sets the optional diagnostic observer for completed PulseAudio renders.</summary>
    internal PulseRenderObserver? ObservePulseRender { get; set; }

    /// <summary>Gets the cycles rendered so far.</summary>
    internal long Cycles => Interlocked.Read(ref _cycles);

    /// <inheritdoc />
    public void Start(IMixerRender render, TimeProvider clock)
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
        _connection = PulseConnection.TryOpen("DENICE browser audio", clock);
        if (_connection is not { } connection)
        {
            _device = new LinuxAlsaOutput();
            _device.Start(render, clock);
            return;
        }

        connection.Locked(() =>
        {
            _stream = connection.NewStream("DENICE browser mix", 2);
            ServiceLookup.Get<IPulseAudio>().StreamSetWriter(_stream, this);
            var attributes = new PulseBufferAttributes { MaximumLength = uint.MaxValue, TargetLength = 960 * 8, Prebuffer = uint.MaxValue, MinimumRequest = 240 * 8, FragmentSize = uint.MaxValue };
            if (ServiceLookup.Get<IPulseAudio>().StreamConnectPlayback(_stream, in attributes, PulseNative.AdjustLatency) < 0)
            {
                throw new InvalidOperationException("DENICE's mixer stream could not connect to the default sink.");
            }
        });
        int state = -1;
        connection.WaitUntil(
            () =>
            {
                state = ServiceLookup.Get<IPulseAudio>().StreamGetState(_stream);
                return state is PulseNative.StreamReady or 3;
            },
            clock,
            "the mixer stream");
        if (state != PulseNative.StreamReady)
        {
            throw new InvalidOperationException($"DENICE's mixer stream failed (state {state}, context error {ServiceLookup.Get<IPulseAudio>().ContextErrno(connection.Context)}).");
        }

        MixerOutputStart.WaitForFirstCycle(() => Cycles, clock);
        AudioTrace.Note("DENICE mixer output: libpulse playback stream on the default sink, 48 kHz float stereo");
    }

    /// <inheritdoc />
    public void Stop() => Dispose();

    /// <inheritdoc />
    public void Dispose()
    {
        _device?.Stop();
        _device = null;
        _started = false;
        if (_connection is null)
        {
            return;
        }

        if (_stream != 0)
        {
            _connection.Locked(() =>
            {
                _ = ServiceLookup.Get<IPulseAudio>().StreamDisconnect(_stream);
                ServiceLookup.Get<IPulseAudio>().StreamUnref(_stream);
            });
        }

        _connection.Dispose();
        _connection = null;
        _stream = 0;
    }

    /// <inheritdoc />
    public void WriteRequested(nint stream, int bytes)
    {
        // The libpulse write callback, on its mainloop thread: it renders the registered mixer core, which BrowserMixer
        // hands to Start as the render, and gets it where it is used.
        if (!_started)
        {
            return;
        }

        MixerCore render = ServiceLookup.Get<MixerCore>();

        try
        {
            // Each chunk is one mixer cycle of at most MaximumCycleFrames frames, rendered into the server's own buffer.
            for (int frames = bytes / FrameBytes; frames > 0;)
            {
                int written = ServiceLookup.Get<IPulseAudio>().StreamWriteInterleaved(stream, Math.Min(frames, MixerCore.MaximumCycleFrames) * FrameBytes, this);
                if (written <= 0)
                {
                    return;
                }

                _ = Interlocked.Increment(ref _cycles);
                frames -= written / FrameBytes;
            }
        }
        catch (Exception error) when (render.Failures.Record(CallbackSites.MixerRender, error))
        {
            // Recorded for the main thread: a managed exception must not cross the libpulse callback.
        }
    }

    /// <inheritdoc />
    public void Fill(Span<float> interleaved)
    {
        if (!_started)
        {
            interleaved.Clear();
            return;
        }

        // Called inside WriteRequested on the libpulse mainloop thread; the clock is the run's clock from the lookup.
        MixerCore render = ServiceLookup.Get<MixerCore>();
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();

        int chunk = Math.Min(interleaved.Length / 2, MixerCore.MaximumCycleFrames);
        long host = FrameClock.Nanoseconds(clock.GetTimestamp(), clock.TimestampFrequency);
        if (_pulseFrames == 0)
        {
            _pulseCaptureOrigin = host;
            _pulseCaptureThrough = host;
        }

        // PulseAudio requests consecutive frames and can request several chunks at once. The recording taps that
        // sample sequence before submission to the sink. Keep the callback clock for scheduling the mix itself.
        long capture = _pulseCaptureThrough;
        _pulseFrames += chunk;
        _pulseCaptureThrough = _pulseCaptureOrigin + FrameClock.Nanoseconds(_pulseFrames, MixerCore.SampleRate);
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
