// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The callbacks DENICE's own libpulse client registers: the mainloop signal for state changes and completed operations,
/// a stream's write requests and read notifications reaching a managed writer or reader, and the module operations. Each
/// callback's userdata is a handle the owner holds until the stream is released or the operation completes; the samples
/// cross as spans valid only for the call.
/// </summary>
internal sealed unsafe partial class PulseAudio
{
    private static readonly Lock CallbackGate = new();
    private static readonly Dictionary<nint, GCHandle> StreamHandles = [];

    private static nint SignalCallback => (nint)(delegate* unmanaged<nint, nint, void>)&Signal;

    private static nint WriteRequestedCallback => (nint)(delegate* unmanaged<nint, nuint, nint, void>)&WriteRequested;

    /// <inheritdoc />
    public void StreamSetReader(nint stream, IPulseStreamReader reader)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        ArgumentNullException.ThrowIfNull(reader);
        PaStreamSetReadCallback(stream, (nint)(delegate* unmanaged<nint, nuint, nint, void>)&ReadAvailable, Hold(stream, reader));
    }

    /// <inheritdoc />
    public int StreamConnectRecord(nint stream, string device, in PulseBufferAttributes attributes, uint flags)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        return PaStreamConnectRecord(stream, device, in attributes, flags);
    }

    /// <inheritdoc />
    public void StreamDrain(nint stream, IPulseStreamReader reader)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        ArgumentNullException.ThrowIfNull(reader);
        while (PaStreamPeek(stream, out nint data, out nuint bytes) >= 0 && bytes != 0)
        {
            // A hole in the stream has no data, only its size.
            reader.Captured(data == 0 ? ReadOnlySpan<byte>.Empty : new ReadOnlySpan<byte>((void*)data, (int)bytes), (int)bytes);
            _ = PaStreamDrop(stream);
        }
    }

    /// <inheritdoc />
    public nint ContextListModules(nint context, nint mainloop, Action<PulseModuleInfo> listed)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        ArgumentNullException.ThrowIfNull(listed);
        GCHandle box = GCHandle.Alloc(new ModuleCallback<Action<PulseModuleInfo>>(listed, mainloop));
        nint operation = PaContextGetModuleInfoList(context, (nint)(delegate* unmanaged<nint, byte*, int, nint, void>)&ModuleListed, GCHandle.ToIntPtr(box));
        return FreeUnlessStarted(operation, box);
    }

    /// <inheritdoc />
    public nint ContextLoadModule(nint context, string name, string argument, nint mainloop, Action<uint> loaded)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        ArgumentNullException.ThrowIfNull(loaded);
        GCHandle box = GCHandle.Alloc(new ModuleCallback<Action<uint>>(loaded, mainloop));
        nint operation = PaContextLoadModule(context, name, argument, (nint)(delegate* unmanaged<nint, uint, nint, void>)&ModuleLoaded, GCHandle.ToIntPtr(box));
        return FreeUnlessStarted(operation, box);
    }

    /// <inheritdoc />
    public nint ContextUnloadModule(nint context, uint index, nint mainloop)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        return PaContextUnloadModule(context, index, (nint)(delegate* unmanaged<nint, int, nint, void>)&Succeeded, mainloop);
    }

    /// <inheritdoc />
    public int OperationGetState(nint operation)
    {
        ArgumentOutOfRangeException.ThrowIfZero(operation);
        return PaOperationGetState(operation);
    }

    /// <inheritdoc />
    public void OperationUnref(nint operation)
    {
        ArgumentOutOfRangeException.ThrowIfZero(operation);
        PaOperationUnref(operation);
    }

    // The callback object a stream's write or read callback reaches, held until the stream is released.
    private static nint Hold(nint stream, object callback)
    {
        GCHandle handle = GCHandle.Alloc(callback);
        lock (CallbackGate)
        {
            if (StreamHandles.Remove(stream, out GCHandle previous))
            {
                previous.Free();
            }

            StreamHandles[stream] = handle;
        }

        return GCHandle.ToIntPtr(handle);
    }

    private static void Release(nint stream)
    {
        lock (CallbackGate)
        {
            if (StreamHandles.Remove(stream, out GCHandle handle))
            {
                handle.Free();
            }
        }
    }

    // An operation libpulse refused never calls back, so its callback handle is freed at once.
    private static nint FreeUnlessStarted(nint operation, GCHandle box)
    {
        if (operation == 0)
        {
            box.Free();
        }

        return operation;
    }

    private static Span<float> Floats(nint data, int count) => new((void*)data, count);

    [UnmanagedCallersOnly]
    private static void Signal(nint source, nint mainloop) => Instance.MainloopSignal(mainloop, 0);

    [UnmanagedCallersOnly]
    private static void Succeeded(nint source, int success, nint mainloop) => Instance.MainloopSignal(mainloop, 0);

    [UnmanagedCallersOnly]
    private static void WriteRequested(nint stream, nuint bytes, nint userdata)
    {
        if (GCHandle.FromIntPtr(userdata).Target is IPulseStreamWriter writer)
        {
            writer.WriteRequested(stream, (int)bytes);
        }
    }

    [UnmanagedCallersOnly]
    private static void ReadAvailable(nint stream, nuint bytes, nint userdata)
    {
        if (GCHandle.FromIntPtr(userdata).Target is IPulseStreamReader reader)
        {
            reader.ReadAvailable(stream);
        }
    }

    [UnmanagedCallersOnly]
    private static void ModuleListed(nint context, byte* info, int last, nint userdata)
    {
        // pa_module_info: index (0), name (8), argument (16), ...
        var box = GCHandle.FromIntPtr(userdata);
        var callback = (ModuleCallback<Action<PulseModuleInfo>>)box.Target!;
        if (last != 0)
        {
            box.Free();
        }
        else if (info != null)
        {
            callback.Action(new PulseModuleInfo(*(uint*)info, Marshal.PtrToStringUTF8(*(nint*)(info + 8)), Marshal.PtrToStringUTF8(*(nint*)(info + 16))));
        }

        Instance.MainloopSignal(callback.Mainloop, 0);
    }

    [UnmanagedCallersOnly]
    private static void ModuleLoaded(nint context, uint index, nint userdata)
    {
        var box = GCHandle.FromIntPtr(userdata);
        var callback = (ModuleCallback<Action<uint>>)box.Target!;
        box.Free();
        callback.Action(index);
        Instance.MainloopSignal(callback.Mainloop, 0);
    }

    [LibraryImport(Library, EntryPoint = "pa_stream_set_read_callback")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void PaStreamSetReadCallback(nint stream, nint callback, nint userdata);

    [LibraryImport(Library, EntryPoint = "pa_stream_connect_record", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaStreamConnectRecord(nint stream, string device, in PulseBufferAttributes attributes, uint flags);

    [LibraryImport(Library, EntryPoint = "pa_stream_peek")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaStreamPeek(nint stream, out nint data, out nuint bytes);

    [LibraryImport(Library, EntryPoint = "pa_stream_drop")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaStreamDrop(nint stream);

    [LibraryImport(Library, EntryPoint = "pa_context_get_module_info_list")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint PaContextGetModuleInfoList(nint context, nint callback, nint userdata);

    [LibraryImport(Library, EntryPoint = "pa_context_load_module", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint PaContextLoadModule(nint context, string name, string argument, nint callback, nint userdata);

    [LibraryImport(Library, EntryPoint = "pa_context_unload_module")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint PaContextUnloadModule(nint context, uint index, nint callback, nint userdata);

    [LibraryImport(Library, EntryPoint = "pa_operation_get_state")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaOperationGetState(nint operation);

    [LibraryImport(Library, EntryPoint = "pa_operation_unref")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void PaOperationUnref(nint operation);

    /// <summary>A module operation's callback and the mainloop it signals.</summary>
    /// <typeparam name="T">The callback's type.</typeparam>
    /// <param name="Action">The callback.</param>
    /// <param name="Mainloop">The mainloop.</param>
    private sealed record ModuleCallback<T>(T Action, nint Mainloop);
}
