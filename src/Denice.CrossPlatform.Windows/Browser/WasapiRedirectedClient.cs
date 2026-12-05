// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The DENICE IAudioClient, IAudioRenderClient and IAudioClock a wrapped render endpoint activates for Chromium. It
/// reports a 48 kHz float stereo mix format, accepts shared event-driven Initialize, signals Chromium's event once per
/// mixer cycle, reports frames not yet mixed as padding and queues what Chromium releases for the mixer. Its clock
/// reports frames mixed since the last Reset against the QPC time of the latest cycle: as WASAPI documents, Reset
/// "resets the audio clock stream position to 0". Chromium re-seeds its written-frame count at every Start and takes
/// the output delay as written minus played, so a position that kept counting across Reset made that delay zero and
/// let the page's output clock run ahead of the mix (run 46174966091). Chromium's COM reference owns each client, so it is
/// made by the registered <see cref="RedirectedClientMaker"/>; it reaches the started mixer core, the clock and the
/// redirection probe through the lookup, and names itself to the probe by its queue.
/// </summary>
[GeneratedComClass]
internal sealed partial class WasapiRedirectedClient : IAudioClient, IAudioRenderClient, IAudioClock, IRedirectedSource, IDisposable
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
    /// <param name="device">The endpoint id Chromium asked for.</param>
    internal WasapiRedirectedClient(string device)
    {
        _device = device;
        ServiceLookup.Get<IWindowsRedirectionProbe>().OnClientCreated(device, _ring);
    }

    private int FrameBytes => _channels * (_bits / 8);

    private int BufferBytes => (int)_bufferFrames * FrameBytes;

    /// <inheritdoc />
    public int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, nint format, nint session)
    {
        AudioTrace.Count("IAudioClient.Initialize");
        if (_bufferFrames != 0)
        {
            return AlreadyInitialized;
        }

        if (shareMode != 0 || !ReadFormat(format))
        {
            AudioTrace.Note($"IAudioClient.Initialize refused: share mode {shareMode}, {DescribeFormat(format)}");
            return UnsupportedFormat;
        }

        // At least 40 ms: Chromium refills in whole 10 ms packets only when one fits, and a mixer clock that wakes coarsely
        // (about 15.6 ms on a default Windows timer) renders two or three 5 ms cycles at once. A 20 ms buffer could not hold
        // that burst plus the unfillable part of a packet and underran (run 46103627848); 40 ms absorbs it.
        _bufferFrames = (uint)Math.Clamp(bufferDuration * MixerCore.SampleRate / 10_000_000, MinimumBufferFrames, MixerCore.SampleRate);
        _ring.PrebufferFrames = MinimumBufferFrames / 2;
        _buffer = ServiceLookup.Get<IComRuntime>().CopyToTaskMemory(new byte[BufferBytes]);
        AudioTrace.Note($"IAudioClient.Initialize on {_device}: flags 0x{flags:x} (event-driven={(flags & EventCallback) != 0}), buffer {bufferDuration} -> {_bufferFrames} frames, period {periodicity}, {DescribeFormat(format)}");
        _ = ServiceLookup.Get<MixerCore>().Register(this);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetBufferSize(out uint frames)
    {
        frames = _bufferFrames;
        return _bufferFrames == 0 ? NotInitialized : ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetStreamLatency(out long latency)
    {
        latency = 100_000;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetCurrentPadding(out uint frames)
    {
        frames = (uint)Math.Min(_ring.Pending, _bufferFrames);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int IsFormatSupported(int shareMode, nint format, nint closest)
    {
        _ = ServiceLookup.Get<IComRuntime>().Store<nint>(closest, 0);

        bool supported = shareMode == 0 && IsMixable(format);
        AudioTrace.Note($"IAudioClient.IsFormatSupported {DescribeFormat(format)} -> {supported}");
        return supported ? ComNative.Ok : UnsupportedFormat;
    }

    /// <inheritdoc />
    public int GetMixFormat(out nint format)
    {
        format = ComNative.TaskFormat(MixerCore.SampleRate, 2, 32, true);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetDevicePeriod(nint defaultPeriod, nint minimumPeriod)
    {
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        _ = com.Store(defaultPeriod, 100_000L);
        _ = com.Store(minimumPeriod, 30_000L);

        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Start()
    {
        _started = true;
        AudioTrace.Note($"IAudioClient.Start on {_device}");
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Stop()
    {
        _started = false;
        ServiceLookup.Get<IWindowsRedirectionProbe>().OnClientStopped(_ring);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Reset()
    {
        ServiceLookup.Get<IWindowsRedirectionProbe>().OnClientReset(_ring);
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
    public int GetService(in Guid iid, out nint service)
    {
        service = 0;
        Guid asked = iid;
        AudioTrace.Count($"IAudioClient.GetService {asked}");
        if (asked == typeof(IAudioRenderClient).GUID || asked == typeof(IAudioClock).GUID)
        {
            service = ServiceLookup.Get<IComRuntime>().Expose(this, asked);
            return ComNative.Ok;
        }

        AudioTrace.Note($"IAudioClient.GetService E_NOINTERFACE for {asked}");
        return ComNative.NoInterface;
    }

    /// <inheritdoc />
    public int GetBuffer(uint frames, out nint data)
    {
        if (_bufferFrames == 0)
        {
            data = 0;
            return NotInitialized;
        }

        data = _buffer;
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
            WaveFormat.ToStereo(ServiceLookup.Get<IComRuntime>().Borrow<byte>(_buffer, count * FrameBytes), _channels, _floating, left, right);
        }
        else
        {
            AudioTrace.Count("ReleaseBuffer AUDCLNT_BUFFERFLAGS_SILENT");
        }

        ServiceLookup.Get<IWindowsRedirectionProbe>().OnClientReleased(_ring, left, right);
        _ = _ring.Write(left, right);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetFrequency(out ulong frequency)
    {
        frequency = MixerCore.SampleRate;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetPosition(out ulong position, nint counter)
    {
        long mixed = _ring.Mixed - Interlocked.Read(ref _positionBase);
        long reportedCounter = Interlocked.Read(ref _counter);
        position = (ulong)mixed;
        _ = ServiceLookup.Get<IComRuntime>().Store(counter, (ulong)reportedCounter);
        ServiceLookup.Get<IWindowsRedirectionProbe>().OnClientPosition(_ring, mixed, reportedCounter);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetCharacteristics(out uint characteristics)
    {
        characteristics = 0;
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
        Interlocked.Exchange(ref _counter, (long)ComNative.Counter100ns());
        _event?.Set();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        ServiceLookup.Get<MixerCore>().Unregister(this);
        _event?.Dispose();
        _event = null;
        if (_buffer != 0)
        {
            ServiceLookup.Get<IComRuntime>().FreeTaskMemory(_buffer);
            _buffer = 0;
        }
    }

    private static bool IsMixable(nint format) => format != 0 && ComNative.ReadFormat(format).IsMixable(MixerCore.SampleRate);

    private static string DescribeFormat(nint format) => format == 0 ? "no format" : ComNative.ReadFormat(format).Describe();

    private bool ReadFormat(nint format)
    {
        if (!IsMixable(format))
        {
            return false;
        }

        WaveFormat wave = ComNative.ReadFormat(format);
        _channels = wave.Channels;
        _bits = wave.Bits;
        _floating = wave.Floating;
        return true;
    }
}
