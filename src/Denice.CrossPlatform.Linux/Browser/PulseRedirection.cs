// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// What answers Chromium's redirected PulseAudio playback names (windows-linux-audio-proof.md, Linux interception
/// boundary, measured in proof stages L1 and L2), with handles and no pointers: the replacements, the real functions,
/// Chromium's callbacks and its mainloop's time events are the PulseAudio owner's (<see cref="IPulseRedirectionHost"/>).
/// pa_stream_new still creates Chromium's real stream; pa_stream_connect_playback turns it into a
/// <see cref="PulsePlaybackStream"/> pulled by the mixer, and pa_stream_connect_record leaves it real. Every call on a
/// stream DENICE did not take over goes to the real function. pa_context_get_server_info is passed through with its sample
/// rate set to 48000. It also traces libcef.so's redirected dlsym lookups.
/// </summary>
internal sealed class PulseRedirection : IPulseRedirection
{
    private const int StreamReady = 2;
    private const int StreamTerminated = 4;
    private const uint InvalidIndex = uint.MaxValue;
    private const uint StartCorked = 0x1;
    private readonly Lock _gate = new();
    private readonly Dictionary<Handle, PulsePlaybackStream> _playback = [];
    private readonly Dictionary<Handle, PendingStream> _pending = [];

    /// <summary>Initializes a new instance of the <see cref="PulseRedirection"/> class; made only in
    /// <see cref="Registration.Register"/>. <see cref="LinuxBrowserAudioRedirection.Install"/> installs it with the owner.</summary>
    internal PulseRedirection()
    {
    }

    /// <inheritdoc />
    public int OpenStreams
    {
        get
        {
            lock (_gate)
            {
                return _playback.Count;
            }
        }
    }

    /// <summary>
    /// Gets how the owner offers a taken stream's write requests on Chromium's mainloop: every 2.5 ms, at most eight
    /// requests per tick.
    /// </summary>
    internal static PulseRequestPacing Pacing => new(2500, 8);

    /// <inheritdoc />
    public void SymbolLookedUp(string? name, bool redirected)
    {
        ServiceLookup.Get<IAudioTrace>().Count("dlsym lookups by libcef");
        if (name is not null && (name.StartsWith("pa_", StringComparison.Ordinal) || name.StartsWith("spd_", StringComparison.Ordinal) || name.StartsWith("snd_", StringComparison.Ordinal)))
        {
            ServiceLookup.Get<IAudioTrace>().Count($"dlsym {name[..name.IndexOf('_', StringComparison.Ordinal)]}_* lookups");
        }

        if (redirected)
        {
            ServiceLookup.Get<IAudioTrace>().Count("dlsym pa_* lookups redirected");
            ServiceLookup.Get<IAudioTrace>().Note($"dlsym {name} redirected");
        }
    }

    /// <inheritdoc />
    public void ContextCreated(Handle context, string? name) => ServiceLookup.Get<IAudioTrace>().Note($"pa_context_new {name} -> {context}");

    /// <inheritdoc />
    public void ServerInfoRequested() => ServiceLookup.Get<IAudioTrace>().Count("pa_context_get_server_info");

    /// <inheritdoc />
    public uint ServerInfoArrived(uint serverRate, byte channels, string? defaultSink)
    {
        ServiceLookup.Get<IAudioTrace>().Note($"pa_context_get_server_info: server rate {serverRate} reported to Chromium as {IMixer.SampleRate}, channels {channels}, default sink {defaultSink}");
        return IMixer.SampleRate;
    }

    /// <inheritdoc />
    public void StreamCreated(Handle stream, Handle context, string? name, PulseStreamFormat format)
    {
        var pending = new PendingStream(format.Format, format.Rate, format.Channels);
        lock (_gate)
        {
            _pending[stream] = pending;
        }

        ServiceLookup.Get<IAudioTrace>().Note($"pa_stream_new {name} -> {stream} format {pending.Format} rate {pending.Rate} channels {pending.Channels}");
    }

    /// <inheritdoc />
    public int? ConnectPlayback(Handle stream, string? device, PulseBufferLengths? buffer, uint flags)
    {
        try
        {
            PendingStream pending;
            lock (_gate)
            {
                if (!_pending.Remove(stream, out pending))
                {
                    ServiceLookup.Get<IAudioTrace>().Count("real playback connects");
                    ServiceLookup.Get<IAudioTrace>().Note($"UNREDIRECTED pa_stream_connect_playback {stream}");
                    return null;
                }
            }

            return Redirect(stream, pending, device, buffer, flags);
        }
        catch (Exception error) when (ServiceLookup.Get<IRedirectionFailures>().Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return -1;
        }
    }

    /// <inheritdoc />
    public void RecordConnecting(Handle stream, string? device)
    {
        lock (_gate)
        {
            _ = _pending.Remove(stream);
        }

        ServiceLookup.Get<IAudioTrace>().Count("record connects forwarded");
        ServiceLookup.Get<IAudioTrace>().Note($"pa_stream_connect_record {stream} device={device ?? "(default)"} forwarded to the real library");
    }

    /// <inheritdoc />
    public int State(Handle stream) => Held(stream).State;

    /// <inheritdoc />
    public int RequestBytes(Handle stream) => Held(stream).RequestBytes;

    /// <inheritdoc />
    public int WriteRequestBytes(Handle stream)
    {
        try
        {
            return Held(stream).NextRequestBytes();
        }
        catch (Exception error) when (ServiceLookup.Get<IRedirectionFailures>().Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return 0;
        }
    }

    /// <inheritdoc />
    public int Write(Handle stream, ReadOnlySpan<byte> data, long offset, int seek)
    {
        try
        {
            if (offset != 0 || seek != 0)
            {
                ServiceLookup.Get<IAudioTrace>().Count("writes with a seek");
            }

            Held(stream).Write(data);
            return 0;
        }
        catch (Exception error) when (ServiceLookup.Get<IRedirectionFailures>().Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return -1;
        }
    }

    /// <inheritdoc />
    public void Cork(Handle stream, bool corked)
    {
        PulsePlaybackStream playback = Held(stream);
        playback.Corked = corked;
        ServiceLookup.Get<IAudioTrace>().Note($"pa_stream_cork {stream} {(corked ? 1 : 0)} (queued {playback.Ring.Pending} frames)");
    }

    /// <inheritdoc />
    public void Flush(Handle stream)
    {
        PulsePlaybackStream playback = Held(stream);
        ServiceLookup.Get<IAudioTrace>().Note($"pa_stream_flush {stream} discards {playback.Ring.Pending} queued frames");
        playback.Ring.RequestFlush();
    }

    /// <inheritdoc />
    public ulong LatencyMicroseconds(Handle stream)
    {
        ServiceLookup.Get<IAudioTrace>().Count("pa_stream_get_latency (redirected)");
        return Held(stream).LatencyMicroseconds;
    }

    /// <inheritdoc />
    public uint DeviceIndex(Handle stream)
    {
        ServiceLookup.Get<IAudioTrace>().Count("pa_stream_get_device_index (redirected)");
        return InvalidIndex;
    }

    /// <inheritdoc />
    public void Disconnect(Handle stream)
    {
        try
        {
            PulsePlaybackStream playback = Held(stream);
            ServiceLookup.Get<IMixer>().Unregister(playback.MixerHandle);
            playback.State = StreamTerminated;
            ServiceLookup.Get<IAudioTrace>().Note($"pa_stream_disconnect {stream}: requests {playback.Requests}, bytes written {playback.BytesWritten}, frames mixed {playback.Ring.Mixed}, underruns {playback.Ring.Underruns}, overflow frames {playback.Ring.Overflows}");
            ServiceLookup.Get<IAudioTrace>().Count("redirected playback disconnects");
        }
        catch (Exception error) when (ServiceLookup.Get<IRedirectionFailures>().Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
        }
    }

    /// <inheritdoc />
    public void Release(Handle stream)
    {
        try
        {
            PulsePlaybackStream? playback;
            lock (_gate)
            {
                _ = _playback.Remove(stream, out playback);
                _ = _pending.Remove(stream);
            }

            if (playback is not null)
            {
                ServiceLookup.Get<IMixer>().Unregister(playback.MixerHandle);
            }
        }
        catch (Exception error) when (ServiceLookup.Get<IRedirectionFailures>().Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
        }
    }

    /// <inheritdoc />
    public bool Failed(Exception failure) => ServiceLookup.Get<IRedirectionFailures>().RecordOwner(failure);

    private PulsePlaybackStream? Find(Handle stream)
    {
        lock (_gate)
        {
            return _playback.GetValueOrDefault(stream);
        }
    }

    // The owner asks about a stream only after the target took it at connect.
    private PulsePlaybackStream Held(Handle stream) => Find(stream) ?? throw new InvalidOperationException($"DENICE holds no PulseAudio stream {stream}.");

    private int Redirect(Handle stream, PendingStream pending, string? device, PulseBufferLengths? buffer, uint flags)
    {
        uint tlength = buffer?.TargetLength ?? uint.MaxValue;
        uint minreq = buffer?.MinimumRequest ?? uint.MaxValue;
        int bytesPerFrame = pending.Channels * (pending.Format == PulsePlaybackStream.Signed16 ? 2 : 4);
        int request = minreq is 0 or uint.MaxValue ? pending.Rate / 100 * bytesPerFrame : (int)minreq;
        var playback = new PulsePlaybackStream(stream, pending.Format, pending.Rate, pending.Channels, request)
        {
            Device = device,
            Corked = (flags & StartCorked) != 0,
            State = StreamReady,
        };
        if (pending.Format is not (PulsePlaybackStream.Float32 or PulsePlaybackStream.Signed16))
        {
            ServiceLookup.Get<IRedirectionFailures>().Report($"A browser PulseAudio stream uses sample format {pending.Format}, which DENICE does not convert.");
        }

        lock (_gate)
        {
            _playback[stream] = playback;
        }

        _ = ServiceLookup.Get<IMixer>().Register(playback.MixerHandle);
        ServiceLookup.Get<IAudioTrace>().Count("redirected playback connects");
        ServiceLookup.Get<IAudioTrace>().Note($"redirected pa_stream_connect_playback {stream} device={playback.Device ?? "(default)"} format {pending.Format} rate {pending.Rate} channels {pending.Channels} flags 0x{flags:x} tlength {tlength} minreq {minreq} request {request} bytes");
        return 0;
    }

    /// <summary>A stream created by Chromium whose direction is not known yet.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PendingStream(int Format, int Rate, int Channels);
}
