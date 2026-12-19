// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Audio;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// One Chromium PulseAudio playback stream taken over at pa_stream_connect_playback. Chromium's handle stays the real,
/// never-connected pa_stream it created, so record streams and every unredirected call keep working on the real object.
/// Chromium writes interleaved samples through the redirected pa_stream_begin_write/pa_stream_write; they are folded to
/// stereo, converted to 48 kHz if needed and queued in a <see cref="RedirectedRing"/> that the mixer reads. Write
/// requests are delivered on Chromium's own PulseAudio mainloop thread by the owner's time event on that mainloop's API,
/// so Chromium's write callback runs under its mainloop lock, as with the real library; this stream decides each one
/// (<see cref="NextRequestBytes"/>).
/// </summary>
internal sealed class PulsePlaybackStream : RedirectedStream
{
    /// <summary>PA_SAMPLE_FLOAT32LE.</summary>
    internal const int Float32 = 5;

    /// <summary>PA_SAMPLE_S16LE.</summary>
    internal const int Signed16 = 3;

    private const int RingFrames = IMixer.SampleRate * 2;
    private readonly RedirectedRing _ring = new(RingFrames);
    private readonly LinearResampler? _leftResampler;
    private readonly LinearResampler? _rightResampler;
    private volatile bool _corked;

    /// <summary>Initializes a new instance of the <see cref="PulsePlaybackStream"/> class.</summary>
    /// <param name="handle">Chromium's pa_stream (the real, unconnected stream), as the owner's handle.</param>
    /// <param name="format">The pa_sample_spec format.</param>
    /// <param name="rate">The sample rate.</param>
    /// <param name="channels">The channel count.</param>
    /// <param name="requestBytes">The bytes asked for per write request (Chromium's buffer).</param>
    internal PulsePlaybackStream(Handle handle, int format, int rate, int channels, int requestBytes)
    {
        Handle = handle;
        Format = format;
        Rate = rate;
        Channels = Math.Max(1, channels);
        RequestBytes = requestBytes;
        if (rate != IMixer.SampleRate)
        {
            _leftResampler = new LinearResampler(rate, IMixer.SampleRate);
            _rightResampler = new LinearResampler(rate, IMixer.SampleRate);
        }

        int requestFrames = requestBytes / BytesPerFrame;
        _ring.PrebufferFrames = Math.Max(256, (int)((long)requestFrames * 2 * IMixer.SampleRate / Math.Max(1, rate)));
    }

    /// <summary>Gets Chromium's stream, as the owner's handle.</summary>
    internal Handle Handle { get; }

    /// <summary>Gets the stream's sample format.</summary>
    internal int Format { get; }

    /// <summary>Gets the stream's rate.</summary>
    internal int Rate { get; }

    /// <summary>Gets the stream's channel count.</summary>
    internal int Channels { get; }

    /// <summary>Gets the bytes per write request.</summary>
    internal int RequestBytes { get; }

    /// <summary>Gets the bytes per interleaved frame.</summary>
    internal int BytesPerFrame => Channels * (Format == Signed16 ? 2 : 4);

    /// <summary>Gets or sets the device Chromium asked for, or null for the default.</summary>
    internal string? Device { get; set; }

    /// <summary>Gets or sets the stream state reported to Chromium (pa_stream_state_t).</summary>
    internal int State { get; set; }

    /// <summary>Gets or sets a value indicating whether Chromium has corked the stream.</summary>
    internal bool Corked
    {
        get => _corked;
        set => _corked = value;
    }

    /// <summary>Gets the stream's queue.</summary>
    internal RedirectedRing Ring => _ring;

    /// <summary>Gets the frames to keep queued before another write request is made.</summary>
    internal long TargetFrames => _ring.PrebufferFrames * 2L;

    /// <summary>Gets the write requests delivered.</summary>
    internal long Requests { get; private set; }

    /// <summary>Gets the bytes Chromium wrote.</summary>
    internal long BytesWritten { get; private set; }

    /// <summary>Gets the latency to report to Chromium: queued frames plus one mixer period, in microseconds.</summary>
    internal ulong LatencyMicroseconds => (ulong)((_ring.Pending + 240) * 1_000_000 / IMixer.SampleRate);

    /// <inheritdoc />
    [AllocationFree]
    internal override void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        if (!_corked)
        {
            _ = _ring.MixInto(left, right);
        }
    }

    /// <summary>Chromium's thread: queues interleaved samples as 48 kHz stereo.</summary>
    /// <param name="data">The samples, in place.</param>
    internal void Write(ReadOnlySpan<byte> data)
    {
        BytesWritten += data.Length;
        int frames = data.Length / BytesPerFrame;
        float[] left = new float[frames];
        float[] right = new float[frames];
        for (int frame = 0; frame < frames; frame++)
        {
            left[frame] = Sample(data, (frame * Channels) + 0);
            right[frame] = Sample(data, (frame * Channels) + Math.Min(1, Channels - 1));
        }

        if (_leftResampler is not null && _rightResampler is not null)
        {
            left = _leftResampler.Process(left);
            right = _rightResampler.Process(right);
        }

        _ = _ring.Write(left, right);
    }

    /// <summary>
    /// Chromium's mainloop thread, under its lock: the bytes to ask Chromium for in one write request, until the queue holds
    /// its target; none while the stream is corked or not ready.
    /// </summary>
    /// <returns>The bytes, or zero.</returns>
    internal int NextRequestBytes()
    {
        if (_corked || State != 2 || _ring.Pending >= TargetFrames)
        {
            return 0;
        }

        Requests++;
        return RequestBytes;
    }

    private float Sample(ReadOnlySpan<byte> data, int index) =>
        Format == Signed16
            ? BinaryPrimitives.ReadInt16LittleEndian(data[(index * sizeof(short))..]) / 32768f
            : BinaryPrimitives.ReadSingleLittleEndian(data[(index * sizeof(float))..]);
}
