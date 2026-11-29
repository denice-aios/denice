// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices.Marshalling;
using Denice.CrossPlatform.Windows.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A managed shared-mode IAudioClient and IAudioRenderClient standing in for a device: while started it consumes one
/// 5 ms period (240 frames) of padding and signals its event every 5 ms of the injected clock, and it keeps every frame
/// written to it.
/// </summary>
/// <param name="clock">The injected clock of the device's period.</param>
[GeneratedComClass]
[SuppressMessage("Security", "S6640", Justification = "Test fake of a COM interface with unmanaged buffers.")]
internal sealed unsafe partial class FakeAudioClient(TimeProvider clock) : IAudioClient, IAudioRenderClient, IDisposable
{
    /// <summary>The fake device's buffer, in frames.</summary>
    internal const uint BufferFrames = 960;

    private readonly float[] _buffer = GC.AllocateArray<float>((int)BufferFrames * 2, pinned: true);
    private readonly List<float> _written = [];
    private readonly Lock _gate = new();
    private BorrowedEvent? _event;
    private CancellationTokenSource? _ticks;
    private int _padding;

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
    public int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, nint format, Guid* session)
    {
        ShareMode = shareMode;
        Flags = flags;
        Format = WaveFormat.Read(new ReadOnlySpan<byte>((void*)format, WaveFormat.ExtensibleSize));
        return InitializeStatus;
    }

    /// <inheritdoc />
    public int GetBufferSize(uint* frames)
    {
        *frames = BufferFrames;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetStreamLatency(long* latency)
    {
        *latency = 0;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetCurrentPadding(uint* frames)
    {
        *frames = (uint)Volatile.Read(ref _padding);
        return PaddingStatus;
    }

    /// <inheritdoc />
    public int IsFormatSupported(int shareMode, nint format, nint* closest) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int GetMixFormat(nint* format) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int GetDevicePeriod(long* defaultPeriod, long* minimumPeriod) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int Start()
    {
        var ticks = new CancellationTokenSource();
        _ticks = ticks;
        CancellationToken token = ticks.Token;
        _ = Task.Run(() => Tick(token), token);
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
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetService(Guid* iid, nint* service)
    {
        *service = *iid == typeof(IAudioRenderClient).GUID ? ComNative.Expose(this, *iid) : 0;
        return *service == 0 ? ComNative.NoInterface : ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetBuffer(uint frames, nint* data)
    {
        fixed (float* buffer = _buffer)
        {
            *data = (nint)buffer;
        }

        return frames <= BufferFrames ? ComNative.Ok : unchecked((int)0x88890006);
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
                _written.AddRange(_buffer.AsSpan(0, (int)frames * 2).ToArray());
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

            int padding = Volatile.Read(ref _padding);
            _ = Interlocked.Add(ref _padding, -Math.Min(padding, 240));
            _event?.Set();
        }
    }
}
