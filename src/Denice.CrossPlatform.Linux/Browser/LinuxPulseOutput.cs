// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The Linux mixer output with a PulseAudio-compatible server: one 48 kHz float stereo playback stream on the default
/// sink, through DENICE's own libpulse imports and threaded mainloop. Each server write request is one or more mixer
/// cycles of at most <see cref="MixerCore.MaximumCycleFrames"/> frames.
/// </summary>
internal sealed class LinuxPulseOutput : IMixerOutput, IPulseStreamWriter
{
    private const int FrameBytes = 2 * sizeof(float);
    private static readonly IPulseAudio Pulse = PulseAudio.Shared;
    private readonly float[] _left = new float[MixerCore.MaximumCycleFrames];
    private readonly float[] _right = new float[MixerCore.MaximumCycleFrames];
    private PulseConnection? _connection;
    private bool _started;
    private IMixerRender? _render;
    private TimeProvider? _clock;
    private nint _stream;
    private long _cycles;

    /// <summary>Initializes a new instance of the <see cref="LinuxPulseOutput"/> class.</summary>
    /// <param name="connection">The ready server connection, owned by the output from now on.</param>
    internal LinuxPulseOutput(PulseConnection connection) => _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>Gets the cycles rendered so far.</summary>
    internal long Cycles => Interlocked.Read(ref _cycles);

    /// <inheritdoc />
    public void Start(IMixerRender render, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(clock);
        if (_started || _connection is not { } connection)
        {
            throw new InvalidOperationException("The browser audio output has already started.");
        }

        _started = true;
        _render = render;
        _clock = clock;
        connection.Locked(() =>
        {
            _stream = connection.NewStream("DENICE browser mix", 2);
            Pulse.StreamSetWriter(_stream, this);
            var attributes = new PulseBufferAttributes { MaximumLength = uint.MaxValue, TargetLength = 960 * 8, Prebuffer = uint.MaxValue, MinimumRequest = 240 * 8, FragmentSize = uint.MaxValue };
            if (Pulse.StreamConnectPlayback(_stream, in attributes, PulseNative.AdjustLatency) < 0)
            {
                throw new InvalidOperationException("DENICE's mixer stream could not connect to the default sink.");
            }
        });
        int state = -1;
        connection.WaitUntil(
            () =>
            {
                state = Pulse.StreamGetState(_stream);
                return state is PulseNative.StreamReady or 3;
            },
            clock,
            "the mixer stream");
        if (state != PulseNative.StreamReady)
        {
            throw new InvalidOperationException($"DENICE's mixer stream failed (state {state}, context error {Pulse.ContextErrno(connection.Context)}).");
        }

        MixerOutputStart.WaitForFirstCycle(() => Cycles, clock);
        AudioTrace.Note("DENICE mixer output: libpulse playback stream on the default sink, 48 kHz float stereo");
    }

    /// <inheritdoc />
    public void Stop()
    {
        if (_connection is not { } connection)
        {
            return;
        }

        if (_stream != 0)
        {
            connection.Locked(() =>
            {
                _ = Pulse.StreamDisconnect(_stream);
                Pulse.StreamUnref(_stream);
            });
        }

        connection.Dispose();
        _connection = null;
        _stream = 0;
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    /// <inheritdoc />
    public void WriteRequested(nint stream, int bytes)
    {
        if (_render is not { } render)
        {
            return;
        }

        try
        {
            // Each chunk is one mixer cycle of at most MaximumCycleFrames frames, rendered into the server's own buffer.
            for (int frames = bytes / FrameBytes; frames > 0;)
            {
                int written = Pulse.StreamWriteInterleaved(stream, Math.Min(frames, MixerCore.MaximumCycleFrames) * FrameBytes, this);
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
        if (_render is not { } render || _clock is not { } clock)
        {
            interleaved.Clear();
            return;
        }

        int chunk = Math.Min(interleaved.Length / 2, MixerCore.MaximumCycleFrames);
        long host = (long)(clock.GetTimestamp() * (1_000_000_000.0 / clock.TimestampFrequency));
        render.RenderCycle(_left.AsSpan(0, chunk), _right.AsSpan(0, chunk), host);
        for (int frame = 0; frame < chunk; frame++)
        {
            interleaved[2 * frame] = _left[frame];
            interleaved[(2 * frame) + 1] = _right[frame];
        }
    }
}
