// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The owned <see cref="IPulseAudio"/> adapter: the single owner of <c>libpulse</c> and of libc's <c>gettimeofday</c> and
/// <c>setenv</c> in the native owner table. Its <c>LibraryImport</c> declarations are its own private members. It is <c>internal</c> with a
/// <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed partial class PulseAudio : IPulseAudio
{
    private const string Library = "libpulse.so.0";

    // Private constructor (Wall 1): only this class constructs it.
    private PulseAudio()
    {
    }

    /// <summary>Gets the PulseAudio owner, as its interface.</summary>
    internal static IPulseAudio Shared { get; } = new PulseAudio();

    /// <inheritdoc />
    public PulseTimeValue Now(ulong later)
    {
        if (GetTimeOfDay(out PulseTimeValue time, 0) != 0)
        {
            throw new InvalidOperationException("gettimeofday failed.");
        }

        return time.Add(later);
    }

    /// <inheritdoc />
    public void SetEnvironment(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        if (SetEnv(name, value, 1) != 0)
        {
            throw new InvalidOperationException($"setenv {name} failed.");
        }
    }

    /// <inheritdoc />
    public nint MainloopNew() => ThreadedMainloopNew();

    /// <inheritdoc />
    public void MainloopFree(nint mainloop)
    {
        ArgumentOutOfRangeException.ThrowIfZero(mainloop);
        ThreadedMainloopFree(mainloop);
    }

    /// <inheritdoc />
    public int MainloopStart(nint mainloop)
    {
        ArgumentOutOfRangeException.ThrowIfZero(mainloop);
        return ThreadedMainloopStart(mainloop);
    }

    /// <inheritdoc />
    public void MainloopStop(nint mainloop)
    {
        ArgumentOutOfRangeException.ThrowIfZero(mainloop);
        ThreadedMainloopStop(mainloop);
    }

    /// <inheritdoc />
    public void MainloopLock(nint mainloop)
    {
        ArgumentOutOfRangeException.ThrowIfZero(mainloop);
        ThreadedMainloopLock(mainloop);
    }

    /// <inheritdoc />
    public void MainloopUnlock(nint mainloop)
    {
        ArgumentOutOfRangeException.ThrowIfZero(mainloop);
        ThreadedMainloopUnlock(mainloop);
    }

    /// <inheritdoc />
    public void MainloopSignal(nint mainloop, int waitForAccept)
    {
        ArgumentOutOfRangeException.ThrowIfZero(mainloop);
        ThreadedMainloopSignal(mainloop, waitForAccept);
    }

    /// <inheritdoc />
    public nint MainloopGetApi(nint mainloop)
    {
        ArgumentOutOfRangeException.ThrowIfZero(mainloop);
        return ThreadedMainloopGetApi(mainloop);
    }

    /// <inheritdoc />
    public nint ContextNew(nint api, string name)
    {
        ArgumentOutOfRangeException.ThrowIfZero(api);
        return PaContextNew(api, name);
    }

    /// <inheritdoc />
    public void ContextSetStateCallback(nint context, nint callback, nint userdata)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        PaContextSetStateCallback(context, callback, userdata);
    }

    /// <inheritdoc />
    public int ContextConnect(nint context, nint server, int flags, nint api)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        return PaContextConnect(context, server, flags, api);
    }

    /// <inheritdoc />
    public int ContextGetState(nint context)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        return PaContextGetState(context);
    }

    /// <inheritdoc />
    public int ContextErrno(nint context)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        return PaContextErrno(context);
    }

    /// <inheritdoc />
    public void ContextDisconnect(nint context)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        PaContextDisconnect(context);
    }

    /// <inheritdoc />
    public void ContextUnref(nint context)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        PaContextUnref(context);
    }

    /// <inheritdoc />
    public nint StreamNew(nint context, string name, in PulseSampleSpec spec)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        return PaStreamNew(context, name, in spec, 0);
    }

    /// <inheritdoc />
    public void StreamSetStateCallback(nint stream, nint callback, nint userdata)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        PaStreamSetStateCallback(stream, callback, userdata);
    }

    /// <inheritdoc />
    public void StreamSetWriteCallback(nint stream, nint callback, nint userdata)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        PaStreamSetWriteCallback(stream, callback, userdata);
    }

    /// <inheritdoc />
    public int StreamConnectPlayback(nint stream, in PulseBufferAttributes attributes, uint flags)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        return PaStreamConnectPlayback(stream, 0, in attributes, flags, 0, 0);
    }

    /// <inheritdoc />
    public int StreamGetState(nint stream)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        return PaStreamGetState(stream);
    }

    /// <inheritdoc />
    public int StreamBeginWrite(nint stream, out nint data, ref nuint bytes)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        return PaStreamBeginWrite(stream, out data, ref bytes);
    }

    /// <inheritdoc />
    public int StreamWrite(nint stream, nint data, nuint bytes)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        ArgumentOutOfRangeException.ThrowIfZero(data);
        return PaStreamWrite(stream, data, bytes, 0, 0, 0);
    }

    /// <inheritdoc />
    public int StreamDisconnect(nint stream)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        return PaStreamDisconnect(stream);
    }

    /// <inheritdoc />
    public void StreamUnref(nint stream)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        PaStreamUnref(stream);
    }

    [LibraryImport("libc.so.6", EntryPoint = "gettimeofday")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int GetTimeOfDay(out PulseTimeValue time, nint zone);

    [LibraryImport("libc.so.6", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SetEnv(string name, string value, int overwrite);

    [LibraryImport(Library, EntryPoint = "pa_threaded_mainloop_new")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint ThreadedMainloopNew();

    [LibraryImport(Library, EntryPoint = "pa_threaded_mainloop_free")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void ThreadedMainloopFree(nint mainloop);

    [LibraryImport(Library, EntryPoint = "pa_threaded_mainloop_start")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int ThreadedMainloopStart(nint mainloop);

    [LibraryImport(Library, EntryPoint = "pa_threaded_mainloop_stop")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void ThreadedMainloopStop(nint mainloop);

    [LibraryImport(Library, EntryPoint = "pa_threaded_mainloop_lock")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void ThreadedMainloopLock(nint mainloop);

    [LibraryImport(Library, EntryPoint = "pa_threaded_mainloop_unlock")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void ThreadedMainloopUnlock(nint mainloop);

    [LibraryImport(Library, EntryPoint = "pa_threaded_mainloop_signal")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void ThreadedMainloopSignal(nint mainloop, int waitForAccept);

    [LibraryImport(Library, EntryPoint = "pa_threaded_mainloop_get_api")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint ThreadedMainloopGetApi(nint mainloop);

    [LibraryImport(Library, EntryPoint = "pa_context_new", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint PaContextNew(nint api, string name);

    [LibraryImport(Library, EntryPoint = "pa_context_set_state_callback")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void PaContextSetStateCallback(nint context, nint callback, nint userdata);

    [LibraryImport(Library, EntryPoint = "pa_context_connect")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaContextConnect(nint context, nint server, int flags, nint api);

    [LibraryImport(Library, EntryPoint = "pa_context_get_state")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaContextGetState(nint context);

    [LibraryImport(Library, EntryPoint = "pa_context_errno")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaContextErrno(nint context);

    [LibraryImport(Library, EntryPoint = "pa_context_disconnect")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void PaContextDisconnect(nint context);

    [LibraryImport(Library, EntryPoint = "pa_context_unref")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void PaContextUnref(nint context);

    [LibraryImport(Library, EntryPoint = "pa_stream_new", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint PaStreamNew(nint context, string name, in PulseSampleSpec spec, nint map);

    [LibraryImport(Library, EntryPoint = "pa_stream_set_state_callback")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void PaStreamSetStateCallback(nint stream, nint callback, nint userdata);

    [LibraryImport(Library, EntryPoint = "pa_stream_set_write_callback")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void PaStreamSetWriteCallback(nint stream, nint callback, nint userdata);

    [LibraryImport(Library, EntryPoint = "pa_stream_connect_playback")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaStreamConnectPlayback(nint stream, nint device, in PulseBufferAttributes attributes, uint flags, nint volume, nint sync);

    [LibraryImport(Library, EntryPoint = "pa_stream_get_state")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaStreamGetState(nint stream);

    [LibraryImport(Library, EntryPoint = "pa_stream_begin_write")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaStreamBeginWrite(nint stream, out nint data, ref nuint bytes);

    [LibraryImport(Library, EntryPoint = "pa_stream_write")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaStreamWrite(nint stream, nint data, nuint bytes, nint free, long offset, int seek);

    [LibraryImport(Library, EntryPoint = "pa_stream_disconnect")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PaStreamDisconnect(nint stream);

    [LibraryImport(Library, EntryPoint = "pa_stream_unref")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void PaStreamUnref(nint stream);
}
