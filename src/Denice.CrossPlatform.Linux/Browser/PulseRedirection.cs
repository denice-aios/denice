// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// What answers Chromium's redirected PulseAudio playback names (windows-linux-audio-proof.md, Linux interception
/// boundary, measured in proof stages L1 and L2), with no pointers: the replacements themselves are the PulseAudio owner's
/// (<see cref="IPulseRedirectionHost"/>). pa_stream_new still creates Chromium's real stream; pa_stream_connect_playback
/// turns it into a <see cref="PulsePlaybackStream"/> pulled by the mixer, and pa_stream_connect_record leaves it real. Every
/// call on a stream DENICE did not take over goes to the real function. pa_context_get_server_info is passed through with
/// its sample rate set to 48000; pa_context_new is passed through and its mainloop API kept for the stream's time event.
/// It also decides libcef.so's redirected dlsym lookups (<see cref="ISymbolLookupTarget"/>): a redirected name the real
/// library provides gets its replacement, and the real function is remembered for it.
/// </summary>
internal sealed class PulseRedirection : IPulseRedirection
{
    private const int StreamReady = 2;
    private const int StreamTerminated = 4;
    private const uint InvalidIndex = uint.MaxValue;
    private const uint StartCorked = 0x1;
    private const ulong RequestPeriodMicroseconds = 2500;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, nint> _realFunctions = new(StringComparer.Ordinal);
    private readonly Dictionary<nint, PulsePlaybackStream> _playback = [];
    private readonly Dictionary<nint, PendingStream> _pending = [];
    private readonly Dictionary<nint, nint> _contextApis = [];
    private IReadOnlyDictionary<string, nint> _replacements = new Dictionary<string, nint>(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="PulseRedirection"/> class; made only in
    /// <see cref="Registration.Register"/>. <see cref="Install"/> installs it with the owner.</summary>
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

    /// <inheritdoc />
    public void Install(ElfJumpSlots cef)
    {
        ArgumentNullException.ThrowIfNull(cef);

        // The replacements are in place before the dlsym slot is patched, so every redirected lookup finds them.
        _replacements = ServiceLookup.Get<IPulseRedirectionHost>().Redirect(this);
        ServiceLookup.Get<IImagePatcher>().RedirectSymbolLookups(this, replacement => cef.Patch("dlsym", replacement));
    }

    /// <inheritdoc />
    public nint Resolve(string? name, nint real)
    {
        TraceLookup(name);
        if (name is null || real == 0 || !_replacements.TryGetValue(name, out nint replacement))
        {
            return real;
        }

        lock (_gate)
        {
            _realFunctions[name] = real;
        }

        AudioTrace.Count("dlsym pa_* lookups redirected");
        AudioTrace.Note($"dlsym {name} redirected (real 0x{real:x})");
        return replacement;
    }

    /// <inheritdoc />
    public nint Real(string name)
    {
        lock (_gate)
        {
            return _realFunctions.TryGetValue(name, out nint function) ? function : throw new InvalidOperationException($"libcef.so never looked up {name}.");
        }
    }

    /// <inheritdoc />
    public void ContextCreated(nint context, nint api, string? name)
    {
        lock (_gate)
        {
            _contextApis[context] = api;
        }

        AudioTrace.Note($"pa_context_new {name} -> 0x{context:x}");
    }

    /// <inheritdoc />
    public void ServerInfoRequested() => AudioTrace.Count("pa_context_get_server_info");

    /// <inheritdoc />
    public uint ServerInfoArrived(uint serverRate, byte channels, string? defaultSink)
    {
        AudioTrace.Note($"pa_context_get_server_info: server rate {serverRate} reported to Chromium as {IMixer.SampleRate}, channels {channels}, default sink {defaultSink}");
        return IMixer.SampleRate;
    }

    /// <inheritdoc />
    public void StreamCreated(nint stream, nint context, string? name, PulseSampleSpec spec)
    {
        if (stream == 0)
        {
            return;
        }

        var pending = new PendingStream(context, spec.Format, (int)spec.Rate, spec.Channels);
        lock (_gate)
        {
            _pending[stream] = pending;
        }

        AudioTrace.Note($"pa_stream_new {name} -> 0x{stream:x} format {pending.Format} rate {pending.Rate} channels {pending.Channels}");
    }

    /// <inheritdoc />
    public bool TakeCallback(nint stream, PulseCallback callback, bool write)
    {
        if (Find(stream) is { } playback)
        {
            if (write)
            {
                playback.WriteCallback = callback;
            }
            else
            {
                playback.StateCallback = callback;
            }

            return true;
        }

        lock (_gate)
        {
            if (_pending.TryGetValue(stream, out PendingStream pending))
            {
                _pending[stream] = write ? pending with { WriteCallback = callback } : pending with { StateCallback = callback };
            }
        }

        return false;
    }

    /// <inheritdoc />
    public int? ConnectPlayback(nint stream, string? device, PulseBufferAttributes? attributes, uint flags)
    {
        try
        {
            PendingStream pending;
            lock (_gate)
            {
                if (!_pending.Remove(stream, out pending))
                {
                    AudioTrace.Count("real playback connects");
                    AudioTrace.Note($"UNREDIRECTED pa_stream_connect_playback 0x{stream:x}");
                    return null;
                }
            }

            return Redirect(stream, pending, device, attributes, flags);
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return -1;
        }
    }

    /// <inheritdoc />
    public void RecordConnecting(nint stream, string? device)
    {
        lock (_gate)
        {
            _ = _pending.Remove(stream);
        }

        AudioTrace.Count("record connects forwarded");
        AudioTrace.Note($"pa_stream_connect_record 0x{stream:x} device={device ?? "(default)"} forwarded to the real library");
    }

    /// <inheritdoc />
    public bool Holds(nint stream) => Find(stream) is not null;

    /// <inheritdoc />
    public int State(nint stream) => Held(stream).State;

    /// <inheritdoc />
    public int RequestBytes(nint stream) => Held(stream).RequestBytes;

    /// <inheritdoc />
    public int Write(nint stream, ReadOnlySpan<byte> data, long offset, int seek)
    {
        try
        {
            if (offset != 0 || seek != 0)
            {
                AudioTrace.Count("writes with a seek");
            }

            Held(stream).Write(data);
            return 0;
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return -1;
        }
    }

    /// <inheritdoc />
    public void Cork(nint stream, bool corked)
    {
        PulsePlaybackStream playback = Held(stream);
        playback.Corked = corked;
        AudioTrace.Note($"pa_stream_cork 0x{stream:x} {(corked ? 1 : 0)} (queued {playback.Ring.Pending} frames)");
    }

    /// <inheritdoc />
    public void Flush(nint stream)
    {
        PulsePlaybackStream playback = Held(stream);
        AudioTrace.Note($"pa_stream_flush 0x{stream:x} discards {playback.Ring.Pending} queued frames");
        playback.Ring.RequestFlush();
    }

    /// <inheritdoc />
    public ulong LatencyMicroseconds(nint stream)
    {
        AudioTrace.Count("pa_stream_get_latency (redirected)");
        return Held(stream).LatencyMicroseconds;
    }

    /// <inheritdoc />
    public uint DeviceIndex(nint stream)
    {
        AudioTrace.Count("pa_stream_get_device_index (redirected)");
        return InvalidIndex;
    }

    /// <inheritdoc />
    public void Disconnect(nint stream)
    {
        try
        {
            PulsePlaybackStream playback = Held(stream);
            StopTimer(playback);
            ServiceLookup.Get<IMixer>().Unregister(playback.MixerHandle);
            playback.State = StreamTerminated;
            AudioTrace.Note($"pa_stream_disconnect 0x{stream:x}: requests {playback.Requests}, bytes written {playback.BytesWritten}, frames mixed {playback.Ring.Mixed}, underruns {playback.Ring.Underruns}, overflow frames {playback.Ring.Overflows}");
            AudioTrace.Count("redirected playback disconnects");
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
        }
    }

    /// <inheritdoc />
    public void Release(nint stream)
    {
        PulsePlaybackStream? playback = null;
        try
        {
            lock (_gate)
            {
                _ = _playback.Remove(stream, out playback);
                _ = _pending.Remove(stream);
            }

            if (playback is not null)
            {
                StopTimer(playback);
                ServiceLookup.Get<IMixer>().Unregister(playback.MixerHandle);
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
        }
        finally
        {
            playback?.Dispose();
        }
    }

    /// <inheritdoc />
    public ulong TimerFired(nint timeEvent, nint userdata)
    {
        try
        {
            if (GCHandle.FromIntPtr(userdata).Target is not PulsePlaybackStream playback || playback.TimeEvent != timeEvent)
            {
                return 0;
            }

            playback.ServiceRequests(ServiceLookup.Get<IPulseRedirectionHost>());
            return RequestPeriodMicroseconds;
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return 0;
        }
    }

    private static void TraceLookup(string? name)
    {
        AudioTrace.Count("dlsym lookups by libcef");
        if (name is not null && (name.StartsWith("pa_", StringComparison.Ordinal) || name.StartsWith("spd_", StringComparison.Ordinal) || name.StartsWith("snd_", StringComparison.Ordinal)))
        {
            AudioTrace.Count($"dlsym {name[..name.IndexOf('_', StringComparison.Ordinal)]}_* lookups");
        }
    }

    private static bool Record(Exception error) => ServiceLookup.Get<IMixer>().Failures.Record(CallbackSites.Redirection, error);

    private static void Report(string message) => _ = ServiceLookup.Get<IMixer>().Failures.Record(CallbackSites.Redirection, new RedirectionException(message));

    private static void StartTimer(PulsePlaybackStream playback)
    {
        if (playback.Api == 0)
        {
            Report("A browser PulseAudio stream's mainloop API is unknown, so no write request can be delivered.");
            return;
        }

        playback.TimeEvent = ServiceLookup.Get<IPulseRedirectionHost>().NewTimer(playback.Api, playback.Context);
    }

    private static void StopTimer(PulsePlaybackStream playback)
    {
        if (playback.TimeEvent == 0)
        {
            return;
        }

        ServiceLookup.Get<IPulseRedirectionHost>().FreeTimer(playback.Api, playback.TimeEvent);
        playback.TimeEvent = 0;
    }

    private PulsePlaybackStream? Find(nint stream)
    {
        lock (_gate)
        {
            return _playback.GetValueOrDefault(stream);
        }
    }

    // The owner asks about a held stream only after Holds said so.
    private PulsePlaybackStream Held(nint stream) => Find(stream) ?? throw new InvalidOperationException($"DENICE holds no PulseAudio stream 0x{stream:x}.");

    private int Redirect(nint stream, PendingStream pending, string? device, PulseBufferAttributes? attributes, uint flags)
    {
        // Chromium's real stream is never connected, so its own callbacks can never fire.
        IPulseRedirectionHost host = ServiceLookup.Get<IPulseRedirectionHost>();
        host.ClearRealCallbacks(stream, Real("pa_stream_set_state_callback"), Real("pa_stream_set_write_callback"));
        uint tlength = attributes?.TargetLength ?? uint.MaxValue;
        uint minreq = attributes?.MinimumRequest ?? uint.MaxValue;
        int bytesPerFrame = pending.Channels * (pending.Format == PulsePlaybackStream.Signed16 ? 2 : 4);
        int request = minreq is 0 or uint.MaxValue ? pending.Rate / 100 * bytesPerFrame : (int)minreq;
        var playback = new PulsePlaybackStream(stream, pending.Format, pending.Rate, pending.Channels, request)
        {
            Device = device,
            Corked = (flags & StartCorked) != 0,
            WriteCallback = pending.WriteCallback,
            StateCallback = pending.StateCallback,
            State = StreamReady,
        };
        if (pending.Format is not (PulsePlaybackStream.Float32 or PulsePlaybackStream.Signed16))
        {
            Report($"A browser PulseAudio stream uses sample format {pending.Format}, which DENICE does not convert.");
        }

        lock (_gate)
        {
            _playback[stream] = playback;
            playback.Api = _contextApis.GetValueOrDefault(pending.Context);
        }

        _ = ServiceLookup.Get<IMixer>().Register(playback.MixerHandle);
        StartTimer(playback);
        host.Notify(playback.StateCallback, stream);
        AudioTrace.Count("redirected playback connects");
        AudioTrace.Note($"redirected pa_stream_connect_playback 0x{stream:x} device={playback.Device ?? "(default)"} format {pending.Format} rate {pending.Rate} channels {pending.Channels} flags 0x{flags:x} tlength {tlength} minreq {minreq} request {request} bytes, api 0x{playback.Api:x}");
        return 0;
    }

    /// <summary>A stream created by Chromium whose direction is not known yet.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PendingStream(nint Context, int Format, int Rate, int Channels)
    {
        /// <summary>Gets the write callback set before the stream connected.</summary>
        internal PulseCallback WriteCallback { get; init; }

        /// <summary>Gets the state callback set before the stream connected.</summary>
        internal PulseCallback StateCallback { get; init; }
    }
}
