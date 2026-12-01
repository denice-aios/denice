// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// libcef.dll's WINMM wave-out imports, redirected: every wave-out handle Chromium opens is a DENICE source the mixer
/// pulls, so Chromium's linear wave-out fallback never reaches a device. A written header is marked done, and the
/// handle's event signalled, once the source has room for about two more buffers. Expected opens: 0. The replacements
/// and the WAVEHDR are <see cref="IWaveOutHooks"/>' (Denice.CrossPlatform.Windows.Native); this class is their target.
/// </summary>
/// <param name="context">The mixer and the injected clock the redirected handles use.</param>
internal sealed class WaveOutRedirection(RedirectionContext context) : IWaveOutTarget
{
    private const uint Ok = 0;
    private const uint BadFormat = 32;
    private const uint InvalidHandle = 5;
    private const uint FormatQuery = 0x1;
    private const uint CallbackTypeMask = 0x70000;
    private const uint CallbackEvent = 0x50000;
    private readonly Lock _gate = new();
    private readonly Dictionary<nint, WaveOutSource> _handles = [];
    private long _lastHandle;

    /// <inheritdoc />
    public uint DeviceCount()
    {
        AudioTrace.Count("waveOutGetNumDevs");
        return 1;
    }

    /// <inheritdoc />
    public uint Open(out nint handle, uint device, nint format, nint callback, uint flags)
    {
        handle = 0;
        WaveFormat wave = ComNative.ReadFormat(format);
        AudioTrace.Note($"waveOutOpen device {device} flags 0x{flags:x}: {wave.Describe()}");
        if (!wave.IsMixable(MixerCore.SampleRate))
        {
            // Mixing another rate or layout unconverted would play it wrongly, so the stream is refused and reported.
            context.Refuse($"Chromium opened a wave-out stream DENICE cannot mix ({wave.Describe()}); it was refused.");
            return BadFormat;
        }

        if ((flags & FormatQuery) != 0)
        {
            return Ok;
        }

        AudioTrace.Count("waveOutOpen (redirected)");
        var source = new WaveOutSource(wave.Channels, wave.Bits, (flags & CallbackTypeMask) == CallbackEvent ? callback : 0);

        // A wave-out handle is opaque to its caller: DENICE numbers its own.
        handle = (nint)Interlocked.Increment(ref _lastHandle);
        lock (_gate)
        {
            _handles[handle] = source;
        }

        context.Mixer.Register(source);
        return Ok;
    }

    /// <inheritdoc />
    public uint Write(nint handle, ReadOnlySpan<byte> data)
    {
        if (Find(handle) is not { } source)
        {
            return InvalidHandle;
        }

        source.Queue(data, context.Clock);
        return Ok;
    }

    /// <inheritdoc />
    public void Done(nint handle) => Find(handle)?.Signal();

    /// <inheritdoc />
    public uint Reset(nint handle)
    {
        Find(handle)?.Ring.RequestFlush();
        return Ok;
    }

    /// <inheritdoc />
    public uint Pause(nint handle) => SetPaused(handle, paused: true);

    /// <inheritdoc />
    public uint Restart(nint handle) => SetPaused(handle, paused: false);

    /// <inheritdoc />
    public uint Close(nint handle)
    {
        WaveOutSource? source = null;
        try
        {
            lock (_gate)
            {
                _ = _handles.Remove(handle, out source);
            }

            if (source is not null)
            {
                context.Mixer.Unregister(source);
                AudioTrace.Note($"waveOutClose: frames mixed {source.Ring.Mixed}");
            }
        }
        finally
        {
            source?.Dispose();
        }

        return Ok;
    }

    private uint SetPaused(nint handle, bool paused)
    {
        if (Find(handle) is { } source)
        {
            source.Paused = paused;
        }

        return Ok;
    }

    private WaveOutSource? Find(nint handle)
    {
        lock (_gate)
        {
            return _handles.GetValueOrDefault(handle);
        }
    }

    /// <summary>One redirected wave-out handle.</summary>
    private sealed class WaveOutSource(int channels, int bits, nint completion) : IRedirectedSource, IDisposable
    {
        private readonly BorrowedEvent? _completion = BorrowedEvent.Create(completion);

        internal RedirectedRing Ring { get; } = new(MixerCore.SampleRate * 2) { PrebufferFrames = 960 };

        internal bool Paused { get; set; }

        public void Dispose() => _completion?.Dispose();

        public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
        {
            if (!Paused)
            {
                _ = Ring.MixInto(left, right);
            }
        }

        internal void Queue(ReadOnlySpan<byte> data, TimeProvider time)
        {
            int frames = data.Length / (channels * (bits / 8));
            float[] left = new float[frames];
            float[] right = new float[frames];
            WaveFormat.ToStereo(data, channels, floating: bits != 16, left, right);
            _ = Ring.Write(left, right);
            long started = time.GetTimestamp();
            while (Ring.Pending > frames * 2L && time.GetElapsedTime(started) < TimeSpan.FromSeconds(2))
            {
                Task.Delay(TimeSpan.FromMilliseconds(1), time).GetAwaiter().GetResult();
            }
        }

        internal void Signal() => _completion?.Set();
    }
}
