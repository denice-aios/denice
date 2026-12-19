// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The PulseAudio redirection's own bookkeeping, between the owner's replacements (<see cref="PulseAudio"/>) and the
/// pointer-free <see cref="IPulseRedirectionTarget"/>: it decides the image's dlsym lookups and keeps the real function
/// for each redirected name, each context's mainloop API, and each engine stream with its handle, the callbacks the
/// engine set, and, once the target takes it, its time event. A replacement asks it with the engine's pointers; a member
/// that returns null leaves the call to the real function. It makes no native call of its own: the calls through the
/// engine's functions are <see cref="IPulseEngineCalls"/>'s.
/// </summary>
internal sealed class PulseEngineRedirection : ISymbolLookupTarget
{
    private readonly Lock _gate = new();
    private readonly string _image;
    private readonly IReadOnlyDictionary<string, nint> _replacements;
    private readonly PulseRequestPacing _pacing;
    private readonly Dictionary<string, nint> _realFunctions = new(StringComparer.Ordinal);
    private readonly Dictionary<nint, nint> _contextApis = [];
    private readonly Dictionary<nint, PulseEngineStreamState> _streams = [];

    /// <summary>Initializes a new instance of the <see cref="PulseEngineRedirection"/> class.</summary>
    /// <param name="image">The patched image's path, for failures.</param>
    /// <param name="replacements">The replacement for each redirected name.</param>
    /// <param name="target">What answers the redirected calls.</param>
    /// <param name="pacing">How a taken stream's write requests are offered.</param>
    internal PulseEngineRedirection(string image, IReadOnlyDictionary<string, nint> replacements, IPulseRedirectionTarget target, PulseRequestPacing pacing)
    {
        ArgumentNullException.ThrowIfNull(target);
        _image = image;
        _replacements = replacements;
        Target = target;
        _pacing = pacing;
    }

    /// <summary>Gets what answers the redirected calls.</summary>
    internal IPulseRedirectionTarget Target { get; }

    /// <inheritdoc />
    public nint Resolve(string? name, nint real)
    {
        bool redirected = name is not null && real != 0 && _replacements.ContainsKey(name);
        if (redirected)
        {
            lock (_gate)
            {
                _realFunctions[name!] = real;
            }
        }

        Target.SymbolLookedUp(name, redirected);
        return redirected ? _replacements[name!] : real;
    }

    /// <summary>Gets the real function the image looked up for a redirected name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The real function.</returns>
    /// <exception cref="InvalidOperationException">The image never looked the name up.</exception>
    internal nint Real(string name)
    {
        lock (_gate)
        {
            return _realFunctions.TryGetValue(name, out nint function) ? function : throw new InvalidOperationException($"{_image} never looked up {name}.");
        }
    }

    /// <summary>The engine created a context; its mainloop API is kept for its streams' time events.</summary>
    /// <param name="context">The context.</param>
    /// <param name="api">Its mainloop API.</param>
    /// <param name="name">The client name.</param>
    internal void ContextCreated(nint context, nint api, string? name)
    {
        lock (_gate)
        {
            _contextApis[context] = api;
        }

        Target.ContextCreated(new PulseEngineContext(context), name);
    }

    /// <summary>The engine created a stream; it is kept, with its handle, until it is released.</summary>
    /// <param name="stream">The stream, or zero when creation failed.</param>
    /// <param name="context">Its context.</param>
    /// <param name="name">Its name.</param>
    /// <param name="spec">Its sample specification.</param>
    internal void StreamCreated(nint stream, nint context, string? name, PulseSampleSpec spec)
    {
        if (stream == 0)
        {
            return;
        }

        var state = new PulseEngineStreamState(new PulseEngineStream(stream), context);
        lock (_gate)
        {
            _streams[stream] = state;
        }

        Target.StreamCreated(state.Handle, new PulseEngineContext(context), name, new PulseStreamFormat(spec.Format, (int)spec.Rate, spec.Channels));
    }

    /// <summary>The engine set a stream's state or write callback.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="callback">The callback.</param>
    /// <param name="write">Whether it is the write callback.</param>
    /// <returns><see langword="true"/> when a taken stream keeps it; otherwise the real stream gets it too.</returns>
    internal bool TakeCallback(nint stream, PulseCallback callback, bool write)
    {
        if (Find(stream) is not { } state)
        {
            return false;
        }

        if (write)
        {
            state.WriteCallback = callback;
        }
        else
        {
            state.StateCallback = callback;
        }

        return state.Taken;
    }

    /// <summary>
    /// The engine connects a playback stream. When the target takes it, the real stream's callbacks are silenced, its write
    /// requests are offered on its context's mainloop, and the engine is told it is ready.
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="device">The device, or null for the default.</param>
    /// <param name="attributes">The buffer attributes, or null.</param>
    /// <param name="flags">The pa_stream_flags.</param>
    /// <returns>The result, or null when the real library connects it.</returns>
    internal int? ConnectPlayback(nint stream, string? device, PulseBufferAttributes? attributes, uint flags)
    {
        PulseEngineStreamState? state = Find(stream);
        PulseBufferLengths? buffer = attributes is { } given
            ? new PulseBufferLengths(given.MaximumLength, given.TargetLength, given.Prebuffer, given.MinimumRequest, given.FragmentSize)
            : null;
        int? result = Target.ConnectPlayback(state?.Handle ?? new PulseEngineStream(stream), device, buffer, flags);
        if (result != 0 || state is null)
        {
            return result;
        }

        try
        {
            // Chromium's real stream is never connected, so its own callbacks can never fire.
            IPulseEngineCalls calls = ServiceLookup.Get<IPulseEngineCalls>();
            calls.ClearRealCallbacks(stream, Real("pa_stream_set_state_callback"), Real("pa_stream_set_write_callback"));
            lock (_gate)
            {
                state.Taken = true;
                state.Api = _contextApis.GetValueOrDefault(state.Context);
            }

            StartTimer(state);
            calls.Notify(state.StateCallback, stream);
            return 0;
        }
        catch (Exception failure) when (Target.Failed(failure))
        {
            // Offered to the target: a managed exception must not cross into the engine.
            return -1;
        }
    }

    /// <summary>The engine connects a record stream, which the real library connects.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="device">The device, or null for the default.</param>
    internal void RecordConnecting(nint stream, string? device) =>
        Target.RecordConnecting(Find(stream)?.Handle ?? new PulseEngineStream(stream), device);

    /// <summary>Gets a stream's handle when the target took it; every call on another stream goes to the real library.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The handle, or null.</returns>
    internal PulseEngineStream? Taken(nint stream) => Find(stream) is { Taken: true } state ? state.Handle : null;

    /// <summary>The engine disconnected a stream: a taken one's ticks stop and the target is told.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>Whether the stream was taken; otherwise the real library disconnects it.</returns>
    internal bool Disconnect(nint stream)
    {
        if (Find(stream) is not { Taken: true } state)
        {
            return false;
        }

        StopTimer(state);
        Target.Disconnect(state.Handle);
        return true;
    }

    /// <summary>The engine released a stream, taken or not: a taken one's ticks stop, the target is told, and it is forgotten.</summary>
    /// <param name="stream">The stream.</param>
    internal void Release(nint stream)
    {
        PulseEngineStreamState? state;
        lock (_gate)
        {
            _ = _streams.Remove(stream, out state);
        }

        if (state is { Taken: true })
        {
            StopTimer(state);
        }

        Target.Release(state?.Handle ?? new PulseEngineStream(stream));
        state?.Forget();
    }

    /// <summary>
    /// A taken stream's time event fired on the engine's mainloop, under its lock: its write requests are offered, up to
    /// the pacing's count, while the target asks for bytes.
    /// </summary>
    /// <param name="timeEvent">The time event.</param>
    /// <param name="userdata">The userdata the event was created with.</param>
    /// <returns>The microseconds until it fires again; zero leaves it stopped.</returns>
    internal ulong TimerFired(nint timeEvent, nint userdata)
    {
        try
        {
            if (GCHandle.FromIntPtr(userdata).Target is not PulseEngineStreamState state || state.TimeEvent != timeEvent)
            {
                return 0;
            }

            PulseCallback write = state.WriteCallback;
            for (int round = 0; round < _pacing.RequestsPerTick && write.IsSet; round++)
            {
                int bytes = Target.WriteRequestBytes(state.Handle);
                if (bytes == 0)
                {
                    break;
                }

                ServiceLookup.Get<IPulseEngineCalls>().Request(write, state.Stream, bytes);
            }

            return _pacing.PeriodMicroseconds;
        }
        catch (Exception failure) when (Target.Failed(failure))
        {
            // Offered to the target: a managed exception must not cross into the engine.
            return 0;
        }
    }

    private static void StopTimer(PulseEngineStreamState state)
    {
        if (state.TimeEvent == 0)
        {
            return;
        }

        ServiceLookup.Get<IPulseEngineCalls>().FreeTimer(state.Api, state.TimeEvent);
        state.TimeEvent = 0;
    }

    private void StartTimer(PulseEngineStreamState state)
    {
        if (state.Api == 0)
        {
            _ = Target.Failed(new InvalidOperationException("A browser PulseAudio stream's mainloop API is unknown, so no write request can be delivered."));
            return;
        }

        state.TimeEvent = ServiceLookup.Get<IPulseEngineCalls>().NewTimer(state.Api, state.Userdata);
    }

    private PulseEngineStreamState? Find(nint stream)
    {
        lock (_gate)
        {
            return _streams.GetValueOrDefault(stream);
        }
    }
}
