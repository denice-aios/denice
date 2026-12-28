// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices.Marshalling;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The DENICE IAudioClient, IAudioRenderClient and IAudioClock a wrapped render endpoint activates for Chromium. It
/// reports the mixer's float stereo format, accepts shared event-driven Initialize of a mixable format, owns the COM task
/// memory buffer Chromium writes into, and hands the rest to its <see cref="IRedirectedRenderClient"/>: each released
/// buffer, padding, start and stop, reset, the period event and the clock. Chromium's COM reference owns it, so it is not
/// disposable: the period event Chromium sets is made and owned by its <see cref="IRedirectedRenderClient"/>, and the
/// buffer is a <see cref="TaskMemoryHandle"/> that lives as long as the object and is freed by critical finalization once
/// the object is collected after Chromium's last release.
/// </summary>
[GeneratedComClass]
internal sealed partial class RedirectedAudioClient : IAudioClient, IAudioRenderClient, IAudioClock
{
    private const uint EventCallback = 0x00040000;
    private const uint SilentBuffer = 0x2;
    private const int UnsupportedFormat = unchecked((int)0x88890008);
    private const int NotInitialized = unchecked((int)0x88890001);
    private const int AlreadyInitialized = unchecked((int)0x88890002);
    private const int BufferTooLarge = unchecked((int)0x88890006);
    private const int InvalidSize = unchecked((int)0x88890011);
    private readonly IRedirectedRenderClient _client;
    private readonly string _device;
    private readonly ICefAudioSink _sink;
    private TaskMemoryHandle? _buffer;
    private uint _bufferFrames;
    private WaveFormat _format;

    /// <summary>Initializes a new instance of the <see cref="RedirectedAudioClient"/> class.</summary>
    /// <param name="client">The client's mixer side.</param>
    /// <param name="device">The endpoint id Chromium asked for.</param>
    /// <param name="sink">The redirection's sink: the mixer's rate and the trace.</param>
    internal RedirectedAudioClient(IRedirectedRenderClient client, string device, ICefAudioSink sink)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(sink);
        _client = client;
        _device = device;
        _sink = sink;
    }

    private int FrameBytes => _format.Channels * (_format.Bits / 8);

    /// <inheritdoc />
    public int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, nint format, nint session)
    {
        _sink.Count("IAudioClient.Initialize", 1);
        if (_bufferFrames != 0)
        {
            return AlreadyInitialized;
        }

        if (shareMode != 0 || !IsMixable(format))
        {
            if (_sink.IsTracing)
            {
                _sink.Note(string.Create(CultureInfo.InvariantCulture, $"IAudioClient.Initialize refused: share mode {shareMode}, {DescribeFormat(format)}"));
            }

            return UnsupportedFormat;
        }

        _format = ServiceLookup.Get<IComShapes>().ReadFormat(format);
        _bufferFrames = (uint)_client.Initialize(_format, bufferDuration);
        _buffer = TaskMemoryHandle.Own(ServiceLookup.Get<IComRuntime>().CopyToTaskMemory(new byte[(int)_bufferFrames * FrameBytes]));
        if (_sink.IsTracing)
        {
            _sink.Note(string.Create(CultureInfo.InvariantCulture, $"IAudioClient.Initialize on {_device}: flags 0x{flags:x} (event-driven={(flags & EventCallback) != 0}), buffer {bufferDuration} -> {_bufferFrames} frames, period {periodicity}, {_format.Describe()}"));
        }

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
        frames = (uint)_client.Padding();
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int IsFormatSupported(int shareMode, nint format, nint closest)
    {
        _ = ServiceLookup.Get<IComRuntime>().Store<nint>(closest, 0);

        bool supported = shareMode == 0 && IsMixable(format);
        if (_sink.IsTracing)
        {
            _sink.Note(string.Create(CultureInfo.InvariantCulture, $"IAudioClient.IsFormatSupported {DescribeFormat(format)} -> {supported}"));
        }

        return supported ? ComNative.Ok : UnsupportedFormat;
    }

    /// <inheritdoc />
    public int GetMixFormat(out nint format)
    {
        format = ServiceLookup.Get<IComShapes>().TaskFormat(_sink.SampleRate, 2, 32, true);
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
        _client.SetPlaying(true);
        if (_sink.IsTracing)
        {
            _sink.Note("IAudioClient.Start on " + _device);
        }

        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Stop()
    {
        _client.SetPlaying(false);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Reset()
    {
        _client.Reset();
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int SetEventHandle(nint handle)
    {
        _client.UseEvent(handle == 0 ? null : () => BorrowedEvent.Borrow(handle));
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetService(in Guid iid, out nint service)
    {
        service = 0;
        Guid asked = iid;
        if (_sink.IsTracing)
        {
            _sink.Count(string.Create(CultureInfo.InvariantCulture, $"IAudioClient.GetService {asked}"), 1);
        }

        if (asked == typeof(IAudioRenderClient).GUID || asked == typeof(IAudioClock).GUID)
        {
            service = ServiceLookup.Get<IComRuntime>().Expose(this, asked);
            return ComNative.Ok;
        }

        if (_sink.IsTracing)
        {
            _sink.Note(string.Create(CultureInfo.InvariantCulture, $"IAudioClient.GetService E_NOINTERFACE for {asked}"));
        }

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

        data = _buffer?.Address ?? 0;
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
        if ((flags & SilentBuffer) == 0)
        {
            _client.Submit(ServiceLookup.Get<IComRuntime>().Borrow<byte>(_buffer?.Address ?? 0, count * FrameBytes), count);
        }
        else
        {
            _sink.Count("ReleaseBuffer AUDCLNT_BUFFERFLAGS_SILENT", 1);
            _client.Submit([], count);
        }

        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetFrequency(out ulong frequency)
    {
        frequency = (ulong)_sink.SampleRate;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetPosition(out ulong position, nint counter)
    {
        ClientPosition reported = _client.Position();
        position = (ulong)reported.Frames;
        _ = ServiceLookup.Get<IComRuntime>().Store(counter, (ulong)reported.Counter);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetCharacteristics(out uint characteristics)
    {
        characteristics = 0;
        return ComNative.Ok;
    }

    private static string DescribeFormat(nint format) => format == 0 ? "no format" : ServiceLookup.Get<IComShapes>().ReadFormat(format).Describe();

    private bool IsMixable(nint format) => format != 0 && _client.Accepts(ServiceLookup.Get<IComShapes>().ReadFormat(format));
}
