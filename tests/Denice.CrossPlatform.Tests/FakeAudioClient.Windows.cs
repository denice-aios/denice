// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Native;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A managed shared-mode IAudioClient and IAudioRenderClient standing in for a device: while started it consumes one
/// 5 ms period (240 frames) of padding and signals its event every 5 ms of the injected clock, and it keeps every frame
/// written to it. As WASAPI's does, its GetBuffer refuses more frames than the buffer has free. A stalled device keeps
/// signalling but plays nothing, so its buffer stays full.
/// </summary>
/// <param name="clock">The injected clock of the device's period.</param>
[GeneratedComClass]
internal sealed partial class FakeAudioClient(TimeProvider clock) : IAudioClient, IAudioRenderClient, IDisposable
{
    /// <summary>The fake device's buffer, in frames.</summary>
    internal const uint BufferFrames = 960;

    // The render buffer Chromium would write, native as WASAPI's is: stereo float frames.
    private readonly nint _buffer = ServiceLookup.Get<IComRuntime>().CopyToTaskMemory(new byte[BufferFrames * 2 * sizeof(float)]);
    private readonly List<float> _written = [];
    private readonly Lock _gate = new();
    private BorrowedEvent? _event;
    private CancellationTokenSource? _ticks;
    private int _padding;
    private int _fullPolls;
    private volatile bool _stalled;
    private volatile bool _holding;

    /// <summary>Gets the AUDCLNT_SHAREMODE Initialize received.</summary>
    internal int ShareMode { get; private set; } = -1;

    /// <summary>Gets the stream flags Initialize received.</summary>
    internal uint Flags { get; private set; }

    /// <summary>Gets the format Initialize received.</summary>
    internal WaveFormat Format { get; private set; }

    /// <summary>Gets or sets the HRESULT Initialize returns.</summary>
    internal int InitializeStatus { get; set; }

    /// <summary>Gets or sets the HRESULT GetCurrentPadding returns; anything but S_OK stands for a lost device.</summary>
    internal int PaddingStatus { get; set; }

    /// <summary>Gets or sets the HRESULT GetBuffer returns when the free part would fit; anything but S_OK stands for a lost device.</summary>
    internal int BufferStatus { get; set; }

    /// <summary>Gets or sets a value indicating whether the device has stopped playing while it still signals its period.</summary>
    internal bool Stalled
    {
        get => _stalled;
        set => _stalled = value;
    }

    /// <summary>
    /// Gets or sets a value indicating whether SetEventHandle holds the opening thread until the event it was given is
    /// signalled: an open that hangs inside the stream's setup until the output's Close wakes it.
    /// </summary>
    internal bool HoldsOpenUntilWoken { get; set; }

    /// <summary>Gets a value indicating whether SetEventHandle is holding the opening thread now.</summary>
    internal bool IsHoldingOpen => _holding;

    /// <summary>Gets the GetCurrentPadding calls that found the buffer full.</summary>
    internal int FullPolls => Volatile.Read(ref _fullPolls);

    /// <summary>Gets the frames released with AUDCLNT_BUFFERFLAGS_SILENT.</summary>
    internal long SilentFrames { get; private set; }

    /// <summary>Gets a value indicating whether the stream is started.</summary>
    internal bool IsStarted => _ticks is not null;

    /// <summary>Gets the times the stream was stopped.</summary>
    internal int Stops { get; private set; }

    /// <summary>Gets a copy of the interleaved samples written so far, silence excluded.</summary>
    internal float[] Written
    {
        get
        {
            lock (_gate)
            {
                return [.. _written];
            }
        }
    }

    /// <inheritdoc />
    public int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, nint format, nint session)
    {
        // Each open is a new stream, and a new IAudioClient's buffer starts empty; a test may hand this one fake to several
        // opens, and whatever the last stream left queued is not in the new one.
        _ = Interlocked.Exchange(ref _padding, 0);
        ShareMode = shareMode;
        Flags = flags;
        Format = ServiceLookup.Get<IComShapes>().ReadFormat(format);
        return InitializeStatus;
    }

    /// <inheritdoc />
    public int GetBufferSize(out uint frames)
    {
        frames = BufferFrames;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetStreamLatency(out long latency)
    {
        latency = 0;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetCurrentPadding(out uint frames)
    {
        frames = (uint)Volatile.Read(ref _padding);
        if (frames >= BufferFrames)
        {
            _ = Interlocked.Increment(ref _fullPolls);
        }

        return PaddingStatus;
    }

    /// <inheritdoc />
    public int IsFormatSupported(int shareMode, nint format, nint closest) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int GetMixFormat(out nint format)
    {
        format = 0;
        return ComNative.NotImplemented;
    }

    /// <inheritdoc />
    public int GetDevicePeriod(nint defaultPeriod, nint minimumPeriod) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int Start()
    {
        var ticks = new CancellationTokenSource();
        _ticks = ticks;
        CancellationToken token = ticks.Token;
        _ = DedicatedThread.Run(() => Tick(token));
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Stop()
    {
        _ticks?.Cancel();
        _ticks?.Dispose();
        _ticks = null;
        Stops++;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Reset() => ComNative.Ok;

    /// <inheritdoc />
    public int SetEventHandle(nint handle)
    {
        _event = BorrowedEvent.Create(handle);
        if (HoldsOpenUntilWoken && _event is { } wake)
        {
            _holding = true;
            _ = wake.Event.WaitOne();
            _holding = false;
        }

        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetService(in Guid iid, out nint service)
    {
        service = iid == typeof(IAudioRenderClient).GUID ? ServiceLookup.Get<IComRuntime>().Expose(this, iid) : 0;
        return service == 0 ? ComNative.NoInterface : ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetBuffer(uint frames, out nint data)
    {
        data = _buffer;
        if (frames > BufferFrames - (uint)Volatile.Read(ref _padding))
        {
            return unchecked((int)0x88890006);
        }

        return BufferStatus;
    }

    /// <inheritdoc />
    public int ReleaseBuffer(uint frames, uint flags)
    {
        if ((flags & 0x2) != 0)
        {
            SilentFrames += frames;
        }
        else
        {
            lock (_gate)
            {
                _written.AddRange(ServiceLookup.Get<IComRuntime>().Borrow<float>(_buffer, (int)frames * 2).ToArray());
            }
        }

        _ = Interlocked.Add(ref _padding, (int)frames);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _ticks?.Cancel();
        _ticks?.Dispose();
        _ticks = null;
        _event?.Dispose();
        ServiceLookup.Get<IComRuntime>().FreeTaskMemory(_buffer);
    }

    private void Tick(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                Task.Delay(TimeSpan.FromMilliseconds(5), clock, stop).GetAwaiter().GetResult();
            }
            catch (TaskCanceledException)
            {
                return;
            }

            if (!_stalled)
            {
                // One atomic step: a tick of a stopped stream that lands after the next open emptied the buffer takes it no lower.
                int padding;
                do
                {
                    padding = Volatile.Read(ref _padding);
                }
                while (padding > 0 && Interlocked.CompareExchange(ref _padding, padding - Math.Min(padding, 240), padding) != padding);
            }

            _event?.Set();
        }
    }
}
