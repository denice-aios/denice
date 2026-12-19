// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The owned <see cref="IPulseAudio"/> adapter: the single owner of <c>libpulse</c> and of libc's <c>gettimeofday</c> and
/// <c>setenv</c> in the native owner table. Its <c>LibraryImport</c> declarations are its own private members. It is made only
/// in this assembly's <see cref="Registration.Register"/> and handed out by the lookup as <see cref="IPulseAudio"/>, as
/// <see cref="IPulseRedirectionHost"/> and as <see cref="IPulseEngineCalls"/>.
/// </summary>
internal sealed partial class PulseAudio : IPulseAudio, IPulseRedirectionHost, IPulseEngineCalls
{
    private const string Library = "libpulse.so.0";

    /// <summary>Initializes a new instance of the <see cref="PulseAudio"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal PulseAudio()
    {
    }

    /// <inheritdoc />
    public PulseTimeValue Now(ulong later) =>
        TryNow(later, out PulseTimeValue time) ? time : throw new InvalidOperationException("gettimeofday failed.");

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
    public void ContextSignalOnStateChange(nint context, nint mainloop)
    {
        ArgumentOutOfRangeException.ThrowIfZero(context);
        ArgumentOutOfRangeException.ThrowIfZero(mainloop);
        PaContextSetStateCallback(context, SignalCallback, mainloop);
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
    public void StreamSignalOnStateChange(nint stream, nint mainloop)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        ArgumentOutOfRangeException.ThrowIfZero(mainloop);
        PaStreamSetStateCallback(stream, SignalCallback, mainloop);
    }

    /// <inheritdoc />
    public void StreamSetWriter(nint stream, IPulseStreamWriter writer)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        ArgumentNullException.ThrowIfNull(writer);
        PaStreamSetWriteCallback(stream, WriteRequestedCallback, Hold(stream, writer));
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
    public int StreamWriteInterleaved(nint stream, int bytes, IPulseStreamWriter writer)
    {
        ArgumentOutOfRangeException.ThrowIfZero(stream);
        ArgumentNullException.ThrowIfNull(writer);
        nuint size = (nuint)bytes;
        if (PaStreamBeginWrite(stream, out nint data, ref size) < 0 || data == 0)
        {
            return -1;
        }

        // The server may grant less than asked; never more is written.
        int granted = (int)Math.Min(size, (nuint)bytes);
        writer.Fill(Floats(data, granted / sizeof(float)));
        return PaStreamWrite(stream, data, (nuint)granted, 0, 0, 0) < 0 ? -1 : granted;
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
        Release(stream);
    }

    // The mainloop signal the static callbacks send (pa_threaded_mainloop_signal with no wait for accept).
    private static void SignalMainloop(nint mainloop)
    {
        ArgumentOutOfRangeException.ThrowIfZero(mainloop);
        ThreadedMainloopSignal(mainloop, 0);
    }

    // The wall-clock time later by some microseconds; false when gettimeofday failed. Callbacks use it, as they must not
    // throw.
    private static bool TryNow(ulong later, out PulseTimeValue time)
    {
        if (GetTimeOfDay(out time, 0) != 0)
        {
            return false;
        }

        time = time.Add(later);
        return true;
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
