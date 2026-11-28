// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Denice.CrossPlatform.Browser;

// S3251: the diagnostic hooks are implemented only by the redirection proof build.
#pragma warning disable S3251

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The DENICE IAudioClient, IAudioRenderClient and IAudioClock a wrapped render endpoint activates for Chromium. It
/// reports a 48 kHz float stereo mix format, accepts shared event-driven Initialize, signals Chromium's event once per
/// mixer cycle, reports frames not yet mixed as padding and queues what Chromium releases for the mixer. Its clock
/// reports frames mixed since the last Reset against the QPC time of the latest cycle: as WASAPI documents, Reset
/// "resets the audio clock stream position to 0". Chromium re-seeds its written-frame count at every Start and takes
/// the output delay as written minus played, so a position that kept counting across Reset made that delay zero and
/// let the page's output clock run ahead of the mix (run 46174966091).
/// </summary>
[GeneratedComClass]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio redirection: WASAPI buffers and formats are unmanaged.")]
internal sealed unsafe partial class WasapiRedirectedClient : IAudioClient, IAudioRenderClient, IAudioClock, IRedirectedSource, IDisposable
{
    private const uint EventCallback = 0x00040000;
    private const uint SilentBuffer = 0x2;
    private const int UnsupportedFormat = unchecked((int)0x88890008);
    private const int NotInitialized = unchecked((int)0x88890001);
    private const int AlreadyInitialized = unchecked((int)0x88890002);
    private const int BufferTooLarge = unchecked((int)0x88890006);
    private const int InvalidSize = unchecked((int)0x88890011);
    private const int MinimumBufferFrames = MixerCore.SampleRate / 25;
    private readonly RedirectedRing _ring = new(MixerCore.SampleRate * 2);
    private readonly TimeProvider _clock;
    private readonly string _device;
    private nint _buffer;
    private uint _bufferFrames;
    private int _channels;
    private int _bits;
    private bool _floating;
    private BorrowedEvent? _event;
    private volatile bool _started;
    private long _counter;
    private long _positionBase;

    /// <summary>Initializes a new instance of the <see cref="WasapiRedirectedClient"/> class.</summary>
    /// <param name="clock">The injected clock (QPC timestamps on Windows).</param>
    /// <param name="device">The endpoint id Chromium asked for.</param>
    internal WasapiRedirectedClient(TimeProvider clock, string device)
    {
        _clock = clock;
        _device = device;
    }

    /// <summary>Gets or sets the mixer the client registers with when Chromium initializes it.</summary>
    internal static MixerCore? Mixer { get; set; }

    /// <inheritdoc />
    public int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, nint format, Guid* session)
    {
        RedirectionDiagnostics.Count("IAudioClient.Initialize");
        if (_bufferFrames != 0)
        {
            return AlreadyInitialized;
        }

        if (shareMode != 0 || !ReadFormat(format))
        {
            RedirectionDiagnostics.Note($"IAudioClient.Initialize refused: share mode {shareMode}, {DescribeFormat(format)}");
            return UnsupportedFormat;
        }

        // At least 40 ms: Chromium refills in whole 10 ms packets only when one fits, and a mixer clock that wakes coarsely
        // (about 15.6 ms on a default Windows timer) renders two or three 5 ms cycles at once. A 20 ms buffer could not hold
        // that burst plus the unfillable part of a packet and underran (run 46103627848); 40 ms absorbs it.
        _bufferFrames = (uint)Math.Clamp(bufferDuration * MixerCore.SampleRate / 10_000_000, MinimumBufferFrames, MixerCore.SampleRate);
        _ring.PrebufferFrames = MinimumBufferFrames / 2;
        _buffer = Marshal.AllocHGlobal((int)_bufferFrames * _channels * (_bits / 8));
        RedirectionDiagnostics.Note($"IAudioClient.Initialize on {_device}: flags 0x{flags:x} (event-driven={(flags & EventCallback) != 0}), buffer {bufferDuration} -> {_bufferFrames} frames, period {periodicity}, {DescribeFormat(format)}");
        Mixer?.Register(this);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetBufferSize(uint* frames)
    {
        *frames = _bufferFrames;
        return _bufferFrames == 0 ? NotInitialized : ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetStreamLatency(long* latency)
    {
        *latency = 100_000;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetCurrentPadding(uint* frames)
    {
        *frames = (uint)Math.Min(_ring.Pending, _bufferFrames);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int IsFormatSupported(int shareMode, nint format, nint* closest)
    {
        if (closest != null)
        {
            *closest = 0;
        }

        bool supported = shareMode == 0 && IsMixable(format);
        RedirectionDiagnostics.Note($"IAudioClient.IsFormatSupported {DescribeFormat(format)} -> {supported}");
        return supported ? ComNative.Ok : UnsupportedFormat;
    }

    /// <inheritdoc />
    public int GetMixFormat(nint* format)
    {
        *format = ComNative.TaskFormat(MixerCore.SampleRate, 2, 32, true);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetDevicePeriod(long* defaultPeriod, long* minimumPeriod)
    {
        if (defaultPeriod != null)
        {
            *defaultPeriod = 100_000;
        }

        if (minimumPeriod != null)
        {
            *minimumPeriod = 30_000;
        }

        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Start()
    {
        _started = true;
        RedirectionDiagnostics.Note("IAudioClient.Start on " + _device);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Stop()
    {
        _started = false;
        NoteStopped();
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Reset()
    {
        NoteReset();
        _ring.RequestFlush();

        // Chromium resets only a stopped stream, so nothing is mixed while the base moves.
        Interlocked.Exchange(ref _positionBase, _ring.Mixed);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int SetEventHandle(nint handle)
    {
        _event?.Dispose();
        _event = BorrowedEvent.Create(handle);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetService(Guid* iid, nint* service)
    {
        *service = 0;
        Guid asked = *iid;
        RedirectionDiagnostics.Count("IAudioClient.GetService " + asked);
        if (asked == typeof(IAudioRenderClient).GUID || asked == typeof(IAudioClock).GUID)
        {
            *service = ComNative.Expose(this, asked);
            return ComNative.Ok;
        }

        RedirectionDiagnostics.Note("IAudioClient.GetService E_NOINTERFACE for " + asked);
        return ComNative.NoInterface;
    }

    /// <inheritdoc />
    public int GetBuffer(uint frames, nint* data)
    {
        if (_bufferFrames == 0)
        {
            *data = 0;
            return NotInitialized;
        }

        *data = _buffer;
        return frames <= _bufferFrames ? ComNative.Ok : BufferTooLarge;
    }

    /// <inheritdoc />
    public int ReleaseBuffer(uint frames, uint flags)
    {
        if (frames > _bufferFrames)
        {
            return InvalidSize;
        }

        int count = (int)frames;
        float[] left = new float[count];
        float[] right = new float[count];
        if ((flags & SilentBuffer) == 0)
        {
            for (int frame = 0; frame < count; frame++)
            {
                left[frame] = Sample(frame * _channels);
                right[frame] = Sample((frame * _channels) + Math.Min(1, _channels - 1));
            }
        }
        else
        {
            RedirectionDiagnostics.Count("ReleaseBuffer AUDCLNT_BUFFERFLAGS_SILENT");
        }

        NoteReleased(left, right);
        _ = _ring.Write(left, right);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetFrequency(ulong* frequency)
    {
        *frequency = MixerCore.SampleRate;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetPosition(ulong* position, ulong* counter)
    {
        long mixed = _ring.Mixed - Interlocked.Read(ref _positionBase);
        long reportedCounter = Interlocked.Read(ref _counter);
        *position = (ulong)mixed;
        if (counter != null)
        {
            *counter = (ulong)reportedCounter;
        }

        NotePosition(mixed, reportedCounter);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetCharacteristics(uint* characteristics)
    {
        *characteristics = 0;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        if (!_started)
        {
            return;
        }

        _ = _ring.MixInto(left, right);
        Interlocked.Exchange(ref _counter, (long)ComNative.Counter100ns(_clock));
        _event?.Set();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Mixer?.Unregister(this);
        _event?.Dispose();
        _event = null;
        if (_buffer != 0)
        {
            Marshal.FreeHGlobal(_buffer);
            _buffer = 0;
        }
    }

    private static bool IsMixable(nint format) => format != 0 && ReadWaveFormat(format).IsMixable(MixerCore.SampleRate);

    private static string DescribeFormat(nint format) => format == 0 ? "no format" : ReadWaveFormat(format).Describe();

    private static WaveFormat ReadWaveFormat(nint format) =>
        WaveFormat.Read(new ReadOnlySpan<byte>((void*)format, WaveFormat.SizeOf(*(ushort*)format)));

    private bool ReadFormat(nint format)
    {
        if (!IsMixable(format))
        {
            return false;
        }

        WaveFormat wave = ReadWaveFormat(format);
        _channels = wave.Channels;
        _bits = wave.Bits;
        _floating = wave.Floating;
        return true;
    }

    private float Sample(int index) => _floating ? ((float*)_buffer)[index] : ((short*)_buffer)[index] / 32768f;

    /// <summary>Proof build only: logs the stream's accounting at Stop.</summary>
    partial void NoteStopped();

    /// <summary>Proof build only: logs the frames a Reset discards.</summary>
    partial void NoteReset();

    /// <summary>Proof build only: counts the released and sounding frames.</summary>
    /// <param name="left">The released left channel.</param>
    /// <param name="right">The released right channel.</param>
    partial void NoteReleased(float[] left, float[] right);

    /// <summary>Proof build only: keeps the GetPosition answer for the history logged at Stop.</summary>
    /// <param name="position">The position returned.</param>
    /// <param name="counter">The QPC counter returned, in 100 ns units.</param>
    partial void NotePosition(long position, long counter);
}
