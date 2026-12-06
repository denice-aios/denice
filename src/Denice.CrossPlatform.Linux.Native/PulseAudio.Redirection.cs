// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The browser engine's redirected libpulse calls (<see cref="IPulseRedirectionHost"/>): the replacement functions a
/// patched <c>dlsym</c> hands the engine. Each replacement only translates its arguments: a call on a stream the
/// <see cref="IPulseRedirectionTarget"/> does not hold goes to the real function the engine looked up, and everything
/// else is the target's, with no pointers. The operations handed back for a held stream's cork and flush, and the buffers
/// <c>pa_stream_begin_write</c> hands out, are the owner's own memory.
/// </summary>
internal sealed unsafe partial class PulseAudio
{
    private const int OperationDone = 1;

    // pa_mainloop_api: userdata, io_new, io_enable, io_free, io_set_destroy, time_new (40), time_restart (48), time_free (56).
    private const int TimeNewOffset = 40;
    private const int TimeRestartOffset = 48;
    private const int TimeFreeOffset = 56;

    // pa_server_info: four strings, then pa_sample_spec { format, rate (36), channels (40) }, the default sink name (48), ...
    // 200 bytes in all.
    private const int ServerInfoBytes = 200;
    private const int ServerRateOffset = 36;
    private const int ServerChannelsOffset = 40;
    private const int DefaultSinkOffset = 48;

    private static readonly Lock RedirectionGate = new();

    // The native callback slots (Tim's "strict"): each is read only inside the [UnmanagedCallersOnly] replacements below,
    // which hand what they read to the helpers they use. The operations handed back for a held stream's cork and flush,
    // and the buffers pa_stream_begin_write handed out, exist only for the engine's calls into the replacements.
    private static readonly HashSet<nint> Operations = [];
    private static readonly Dictionary<nint, WriteBuffer> WriteBuffers = [];

    // Written once by Redirect, before the engine can call a replacement.
    private static IPulseRedirectionTarget? redirection;

    private static IReadOnlyDictionary<string, nint> Replacements { get; } = new Dictionary<string, nint>(StringComparer.Ordinal)
    {
        ["pa_context_new"] = (nint)(delegate* unmanaged<nint, byte*, nint>)&ContextNewReplacement,
        ["pa_context_get_server_info"] = (nint)(delegate* unmanaged<nint, nint, nint, nint>)&GetServerInfo,
        ["pa_stream_new"] = (nint)(delegate* unmanaged<nint, byte*, PulseSampleSpec*, nint, nint>)&StreamNewReplacement,
        ["pa_stream_new_with_proplist"] = (nint)(delegate* unmanaged<nint, byte*, PulseSampleSpec*, nint, nint, nint>)&StreamNewWithProplist,
        ["pa_stream_set_state_callback"] = (nint)(delegate* unmanaged<nint, nint, nint, void>)&SetStateCallback,
        ["pa_stream_set_write_callback"] = (nint)(delegate* unmanaged<nint, nint, nint, void>)&SetWriteCallback,
        ["pa_stream_connect_playback"] = (nint)(delegate* unmanaged<nint, byte*, PulseBufferAttributes*, uint, nint, nint, int>)&ConnectPlayback,
        ["pa_stream_connect_record"] = (nint)(delegate* unmanaged<nint, byte*, nint, uint, int>)&ConnectRecord,
        ["pa_stream_get_state"] = (nint)(delegate* unmanaged<nint, int>)&GetState,
        ["pa_stream_begin_write"] = (nint)(delegate* unmanaged<nint, nint*, nuint*, int>)&BeginWrite,
        ["pa_stream_write"] = (nint)(delegate* unmanaged<nint, nint, nuint, nint, long, int, int>)&Write,
        ["pa_stream_cork"] = (nint)(delegate* unmanaged<nint, int, nint, nint, nint>)&Cork,
        ["pa_stream_flush"] = (nint)(delegate* unmanaged<nint, nint, nint, nint>)&Flush,
        ["pa_stream_get_latency"] = (nint)(delegate* unmanaged<nint, ulong*, int*, int>)&GetLatency,
        ["pa_stream_get_device_index"] = (nint)(delegate* unmanaged<nint, uint>)&GetDeviceIndex,
        ["pa_stream_disconnect"] = (nint)(delegate* unmanaged<nint, int>)&Disconnect,
        ["pa_stream_unref"] = (nint)(delegate* unmanaged<nint, void>)&Unref,
        ["pa_operation_get_state"] = (nint)(delegate* unmanaged<nint, int>)&OwnOrRealOperationState,
        ["pa_operation_unref"] = (nint)(delegate* unmanaged<nint, void>)&OwnOrRealOperationUnref,
        ["pa_operation_cancel"] = (nint)(delegate* unmanaged<nint, void>)&OwnOrRealOperationCancel,
    };

    /// <inheritdoc />
    public IReadOnlyDictionary<string, nint> Redirect(IPulseRedirectionTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Interlocked.CompareExchange(ref redirection, target, null) is not null)
        {
            throw new InvalidOperationException("Browser PulseAudio redirection is already installed in this process.");
        }

        return Replacements;
    }

    /// <inheritdoc />
    public void ClearRealCallbacks(nint stream, nint setStateCallback, nint setWriteCallback)
    {
        ArgumentOutOfRangeException.ThrowIfZero(setStateCallback);
        ArgumentOutOfRangeException.ThrowIfZero(setWriteCallback);
        ((delegate* unmanaged<nint, nint, nint, void>)setStateCallback)(stream, 0, 0);
        ((delegate* unmanaged<nint, nint, nint, void>)setWriteCallback)(stream, 0, 0);
    }

    /// <inheritdoc />
    public void Notify(PulseCallback callback, nint stream)
    {
        if (callback.IsSet)
        {
            ((delegate* unmanaged<nint, nint, void>)callback.Procedure)(stream, callback.Userdata);
        }
    }

    /// <inheritdoc />
    public void Request(PulseCallback callback, nint stream, int bytes)
    {
        if (callback.IsSet)
        {
            ((delegate* unmanaged<nint, nuint, nint, void>)callback.Procedure)(stream, (nuint)bytes, callback.Userdata);
        }
    }

    /// <inheritdoc />
    public nint NewTimer(nint api, nint userdata)
    {
        ArgumentOutOfRangeException.ThrowIfZero(api);
        PulseTimeValue due = Now(0);
        var timeNew = (delegate* unmanaged<nint, PulseTimeValue*, nint, nint, nint>)(*(nint*)(api + TimeNewOffset));
        return timeNew(api, &due, (nint)(delegate* unmanaged<nint, nint, PulseTimeValue*, nint, void>)&TimerFired, userdata);
    }

    /// <inheritdoc />
    public void FreeTimer(nint api, nint timeEvent)
    {
        ArgumentOutOfRangeException.ThrowIfZero(api);
        ((delegate* unmanaged<nint, void>)(*(nint*)(api + TimeFreeOffset)))(timeEvent);
    }

    private static string? Text(byte* text) => text == null ? null : Marshal.PtrToStringUTF8((nint)text);

    private static bool IsOwnOperation(HashSet<nint> operations, nint operation)
    {
        lock (RedirectionGate)
        {
            return operations.Contains(operation);
        }
    }

    // A held stream's cork and flush complete before they return: the engine's success callback only signals its
    // mainloop. The operation handed back is the owner's own memory, kept in the replacement's operations.
    private static nint Complete(HashSet<nint> operations, nint stream, nint callback, nint userdata)
    {
        if (callback != 0)
        {
            ((delegate* unmanaged<nint, int, nint, void>)callback)(stream, 1, userdata);
        }

        nint operation = (nint)NativeMemory.AllocZeroed(16);
        lock (RedirectionGate)
        {
            _ = operations.Add(operation);
        }

        return operation;
    }

    [UnmanagedCallersOnly]
    private static nint ContextNewReplacement(nint api, byte* name)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        nint context = ((delegate* unmanaged<nint, byte*, nint>)target.Real("pa_context_new"))(api, name);
        target.ContextCreated(context, api, Text(name));
        return context;
    }

    [UnmanagedCallersOnly]
    private static nint GetServerInfo(nint context, nint callback, nint userdata)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        target.ServerInfoRequested();
        GCHandle box = GCHandle.Alloc(new PulseCallback(callback, userdata));
        return ((delegate* unmanaged<nint, nint, nint, nint>)target.Real("pa_context_get_server_info"))(
            context, (nint)(delegate* unmanaged<nint, byte*, nint, void>)&ServerInfoArrived, GCHandle.ToIntPtr(box));
    }

    [UnmanagedCallersOnly]
    private static void ServerInfoArrived(nint context, byte* info, nint userdata)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        var box = GCHandle.FromIntPtr(userdata);
        var original = (PulseCallback)box.Target!;
        box.Free();
        var forward = (delegate* unmanaged<nint, byte*, nint, void>)original.Procedure;
        if (info == null)
        {
            forward(context, info, original.Userdata);
            return;
        }

        byte* copy = stackalloc byte[ServerInfoBytes];
        new ReadOnlySpan<byte>(info, ServerInfoBytes).CopyTo(new Span<byte>(copy, ServerInfoBytes));
        *(uint*)(copy + ServerRateOffset) = target.ServerInfoArrived(*(uint*)(copy + ServerRateOffset), copy[ServerChannelsOffset], Text(*(byte**)(copy + DefaultSinkOffset)));
        forward(context, copy, original.Userdata);
    }

    [UnmanagedCallersOnly]
    private static nint StreamNewReplacement(nint context, byte* name, PulseSampleSpec* spec, nint map)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        nint stream = ((delegate* unmanaged<nint, byte*, PulseSampleSpec*, nint, nint>)target.Real("pa_stream_new"))(context, name, spec, map);
        target.StreamCreated(stream, context, Text(name), *spec);
        return stream;
    }

    [UnmanagedCallersOnly]
    private static nint StreamNewWithProplist(nint context, byte* name, PulseSampleSpec* spec, nint map, nint properties)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        nint stream = ((delegate* unmanaged<nint, byte*, PulseSampleSpec*, nint, nint, nint>)target.Real("pa_stream_new_with_proplist"))(context, name, spec, map, properties);
        target.StreamCreated(stream, context, Text(name), *spec);
        return stream;
    }

    [UnmanagedCallersOnly]
    private static void SetStateCallback(nint stream, nint callback, nint userdata) =>
        SetCallback(Volatile.Read(ref redirection)!, stream, new PulseCallback(callback, userdata), write: false);

    [UnmanagedCallersOnly]
    private static void SetWriteCallback(nint stream, nint callback, nint userdata) =>
        SetCallback(Volatile.Read(ref redirection)!, stream, new PulseCallback(callback, userdata), write: true);

    private static void SetCallback(IPulseRedirectionTarget target, nint stream, PulseCallback callback, bool write)
    {
        if (!target.TakeCallback(stream, callback, write))
        {
            // Until the stream connects its direction is unknown, so the real stream gets the callback too.
            string name = write ? "pa_stream_set_write_callback" : "pa_stream_set_state_callback";
            ((delegate* unmanaged<nint, nint, nint, void>)target.Real(name))(stream, callback.Procedure, callback.Userdata);
        }
    }

    [UnmanagedCallersOnly]
    private static int ConnectPlayback(nint stream, byte* device, PulseBufferAttributes* attributes, uint flags, nint volume, nint sync)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        return target.ConnectPlayback(stream, Text(device), attributes == null ? null : *attributes, flags) ?? ((delegate* unmanaged<nint, byte*, PulseBufferAttributes*, uint, nint, nint, int>)target.Real("pa_stream_connect_playback"))(stream, device, attributes, flags, volume, sync);
    }

    [UnmanagedCallersOnly]
    private static int ConnectRecord(nint stream, byte* device, nint attributes, uint flags)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        target.RecordConnecting(stream, Text(device));
        return ((delegate* unmanaged<nint, byte*, nint, uint, int>)target.Real("pa_stream_connect_record"))(stream, device, attributes, flags);
    }

    [UnmanagedCallersOnly]
    private static int GetState(nint stream)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        return target.Holds(stream) ? target.State(stream) : ((delegate* unmanaged<nint, int>)target.Real("pa_stream_get_state"))(stream);
    }

    [UnmanagedCallersOnly]
    private static int BeginWrite(nint stream, nint* data, nuint* bytes)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        if (!target.Holds(stream))
        {
            return ((delegate* unmanaged<nint, nint*, nuint*, int>)target.Real("pa_stream_begin_write"))(stream, data, bytes);
        }

        int size = *bytes == nuint.MaxValue ? target.RequestBytes(stream) : (int)*bytes;
        lock (RedirectionGate)
        {
            WriteBuffer buffer = WriteBuffers.GetValueOrDefault(stream);
            if (size > buffer.Bytes)
            {
                NativeMemory.Free((void*)buffer.Address);
                buffer = new WriteBuffer((nint)NativeMemory.Alloc((nuint)size), size);
                WriteBuffers[stream] = buffer;
            }

            *data = buffer.Address;
        }

        *bytes = (nuint)size;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int Write(nint stream, nint data, nuint bytes, nint free, long offset, int seek)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        if (!target.Holds(stream))
        {
            return ((delegate* unmanaged<nint, nint, nuint, nint, long, int, int>)target.Real("pa_stream_write"))(stream, data, bytes, free, offset, seek);
        }

        int result = target.Write(stream, new ReadOnlySpan<byte>((void*)data, (int)bytes), offset, seek);
        if (result == 0 && free != 0)
        {
            ((delegate* unmanaged<nint, void>)free)(data);
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static nint Cork(nint stream, int corked, nint callback, nint userdata)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        if (!target.Holds(stream))
        {
            return ((delegate* unmanaged<nint, int, nint, nint, nint>)target.Real("pa_stream_cork"))(stream, corked, callback, userdata);
        }

        target.Cork(stream, corked != 0);
        return Complete(Operations, stream, callback, userdata);
    }

    [UnmanagedCallersOnly]
    private static nint Flush(nint stream, nint callback, nint userdata)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        if (!target.Holds(stream))
        {
            return ((delegate* unmanaged<nint, nint, nint, nint>)target.Real("pa_stream_flush"))(stream, callback, userdata);
        }

        target.Flush(stream);
        return Complete(Operations, stream, callback, userdata);
    }

    [UnmanagedCallersOnly]
    private static int GetLatency(nint stream, ulong* microseconds, int* negative)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        if (!target.Holds(stream))
        {
            return ((delegate* unmanaged<nint, ulong*, int*, int>)target.Real("pa_stream_get_latency"))(stream, microseconds, negative);
        }

        *microseconds = target.LatencyMicroseconds(stream);
        if (negative != null)
        {
            *negative = 0;
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static uint GetDeviceIndex(nint stream)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        return target.Holds(stream) ? target.DeviceIndex(stream) : ((delegate* unmanaged<nint, uint>)target.Real("pa_stream_get_device_index"))(stream);
    }

    [UnmanagedCallersOnly]
    private static int Disconnect(nint stream)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        if (!target.Holds(stream))
        {
            return ((delegate* unmanaged<nint, int>)target.Real("pa_stream_disconnect"))(stream);
        }

        target.Disconnect(stream);
        return 0;
    }

    [UnmanagedCallersOnly]
    private static void Unref(nint stream)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        target.Release(stream);
        WriteBuffer buffer;
        lock (RedirectionGate)
        {
            _ = WriteBuffers.Remove(stream, out buffer);
        }

        NativeMemory.Free((void*)buffer.Address);
        ((delegate* unmanaged<nint, void>)target.Real("pa_stream_unref"))(stream);
    }

    [UnmanagedCallersOnly]
    private static int OwnOrRealOperationState(nint operation)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        return IsOwnOperation(Operations, operation) ? OperationDone : ((delegate* unmanaged<nint, int>)target.Real("pa_operation_get_state"))(operation);
    }

    [UnmanagedCallersOnly]
    private static void OwnOrRealOperationUnref(nint operation)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        bool own;
        lock (RedirectionGate)
        {
            own = Operations.Remove(operation);
        }

        if (own)
        {
            NativeMemory.Free((void*)operation);
            return;
        }

        ((delegate* unmanaged<nint, void>)target.Real("pa_operation_unref"))(operation);
    }

    [UnmanagedCallersOnly]
    private static void OwnOrRealOperationCancel(nint operation)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        if (!IsOwnOperation(Operations, operation))
        {
            ((delegate* unmanaged<nint, void>)target.Real("pa_operation_cancel"))(operation);
        }
    }

    [UnmanagedCallersOnly]
    private static void TimerFired(nint api, nint timeEvent, PulseTimeValue* time, nint userdata)
    {
        IPulseRedirectionTarget target = Volatile.Read(ref redirection)!;
        ulong next = target.TimerFired(timeEvent, userdata);
        if (next != 0 && TryNow(next, out PulseTimeValue due))
        {
            ((delegate* unmanaged<nint, PulseTimeValue*, void>)(*(nint*)(api + TimeRestartOffset)))(timeEvent, &due);
        }
    }

    /// <summary>A buffer <c>pa_stream_begin_write</c> handed out for a held stream.</summary>
    /// <param name="Address">The buffer.</param>
    /// <param name="Bytes">Its size.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct WriteBuffer(nint Address, int Bytes);
}
