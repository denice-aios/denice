// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The owned <see cref="IWaveOutHooks"/> adapter: the single owner of <c>winmm</c> in the native owner table. Its
/// replacements are <c>[UnmanagedCallersOnly]</c> methods that only translate each call for the target; the translation
/// itself is in the <c>internal</c> methods they forward to, so the tests drive the same path. The target and its open
/// handles (<see cref="WaveOutStreams"/>) are a native callback slot, read only inside the replacements, which hand it to
/// those methods. It is made only in this assembly's <see cref="Registration.Register"/> and handed out only as its
/// interface.
/// </summary>
internal sealed unsafe class WaveOutHooks : IWaveOutHooks
{
    /// <summary>MMSYSERR_NOERROR.</summary>
    internal const uint Ok = 0;

    // WAVEHDR (64-bit): lpData at 0, dwBufferLength at 8, dwFlags at 24.
    private const int DataOffset = 0;
    private const int LengthOffset = 8;
    private const int FlagsOffset = 24;
    private const uint Done = 0x1;
    private const uint Prepared = 0x2;

    // MMSYSERR_INVALHANDLE, for a handle Chromium never opened; MMSYSERR_INVALPARAM, for a null out handle.
    private const uint InvalidHandle = 5;
    private const uint InvalidParameter = 11;

    // WAVE_FORMAT_QUERY; the callback kind in the open flags, and CALLBACK_EVENT.
    private const uint FormatQuery = 0x1;
    private const uint CallbackTypeMask = 0x70000;
    private const uint CallbackEvent = 0x50000;

    private static WaveOutStreams? hookStreams;

    /// <summary>Initializes a new instance of the <see cref="WaveOutHooks"/> class.</summary>
    internal WaveOutHooks()
    {
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, nint> Hook(IWaveOutTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Volatile.Write(ref hookStreams, new WaveOutStreams(target));
        return new Dictionary<string, nint>(StringComparer.Ordinal)
        {
            ["waveOutGetNumDevs"] = (nint)(delegate* unmanaged<uint>)&GetNumDevs,
            ["waveOutOpen"] = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint, uint, uint>)&Open,
            ["waveOutPrepareHeader"] = (nint)(delegate* unmanaged<nint, nint, uint, uint>)&PrepareHeader,
            ["waveOutUnprepareHeader"] = (nint)(delegate* unmanaged<nint, nint, uint, uint>)&UnprepareHeader,
            ["waveOutWrite"] = (nint)(delegate* unmanaged<nint, nint, uint, uint>)&Write,
            ["waveOutReset"] = (nint)(delegate* unmanaged<nint, uint>)&Reset,
            ["waveOutPause"] = (nint)(delegate* unmanaged<nint, uint>)&Pause,
            ["waveOutRestart"] = (nint)(delegate* unmanaged<nint, uint>)&Restart,
            ["waveOutClose"] = (nint)(delegate* unmanaged<nint, uint>)&Close,
        };
    }

    /// <summary>
    /// <c>waveOutOpen</c>, translated: the format is read for the target, and a handle the target opened is numbered,
    /// written through the caller's out pointer and given the caller's completion event.
    /// </summary>
    /// <param name="streams">The target and its open handles, from the replacement's slot.</param>
    /// <param name="handle">The caller's out pointer; WAVE_FORMAT_QUERY callers may pass zero.</param>
    /// <param name="device">The device.</param>
    /// <param name="format">The WAVEFORMATEX.</param>
    /// <param name="callback">The callback (an event handle with CALLBACK_EVENT).</param>
    /// <param name="flags">The open flags.</param>
    /// <returns>The MMRESULT.</returns>
    internal static uint OpenCall(WaveOutStreams streams, nint handle, uint device, nint format, nint callback, uint flags)
    {
        ArgumentNullException.ThrowIfNull(streams);
        WaveOutStream stream = streams.Next();
        uint status = streams.Target.Open(stream, device, ServiceLookup.Get<IComShapes>().ReadFormat(format), flags);
        if (status != Ok || (flags & FormatQuery) != 0)
        {
            return status;
        }

        if (handle == 0)
        {
            _ = streams.Target.Close(stream);
            return InvalidParameter;
        }

        streams.Add(stream, (flags & CallbackTypeMask) == CallbackEvent ? BorrowedEvent.Create(callback) : null);
        *(nint*)handle = stream.Value;
        return status;
    }

    /// <summary>Sets or clears a header's WHDR_PREPARED flag.</summary>
    /// <param name="header">The WAVEHDR.</param>
    /// <param name="prepared">Whether the header is prepared.</param>
    /// <returns>MMSYSERR_NOERROR.</returns>
    internal static uint PrepareCall(nint header, bool prepared)
    {
        uint* flags = (uint*)(header + FlagsOffset);
        *flags = prepared ? *flags | Prepared : *flags & ~Prepared;
        return Ok;
    }

    /// <summary>
    /// <c>waveOutWrite</c>, translated: the target takes the header's data, then the header is marked done and the handle's
    /// completion event signalled.
    /// </summary>
    /// <param name="streams">The target and its open handles, from the replacement's slot.</param>
    /// <param name="handle">The handle.</param>
    /// <param name="header">The WAVEHDR.</param>
    /// <returns>The MMRESULT.</returns>
    internal static uint WriteCall(WaveOutStreams streams, nint handle, nint header)
    {
        ArgumentNullException.ThrowIfNull(streams);
        if (!streams.TryFind(handle, out WaveOutStream? stream, out BorrowedEvent? done))
        {
            return InvalidHandle;
        }

        var data = new ReadOnlySpan<byte>((void*)*(nint*)(header + DataOffset), (int)*(uint*)(header + LengthOffset));
        uint status = streams.Target.Write(stream, data);
        if (status != Ok)
        {
            return status;
        }

        *(uint*)(header + FlagsOffset) |= Done;
        done?.Set();
        return Ok;
    }

    /// <summary><c>waveOutReset</c>, <c>waveOutPause</c> or <c>waveOutRestart</c>, translated; a handle never opened is left alone.</summary>
    /// <param name="streams">The target and its open handles, from the replacement's slot.</param>
    /// <param name="handle">The handle.</param>
    /// <param name="call">The target's call.</param>
    /// <returns>The MMRESULT.</returns>
    internal static uint ControlCall(WaveOutStreams streams, nint handle, Func<IWaveOutTarget, WaveOutStream, uint> call)
    {
        ArgumentNullException.ThrowIfNull(streams);
        ArgumentNullException.ThrowIfNull(call);
        return streams.TryFind(handle, out WaveOutStream? stream, out _) ? call(streams.Target, stream) : Ok;
    }

    /// <summary><c>waveOutClose</c>, translated: the handle is forgotten and its completion event released.</summary>
    /// <param name="streams">The target and its open handles, from the replacement's slot.</param>
    /// <param name="handle">The handle.</param>
    /// <returns>The MMRESULT.</returns>
    internal static uint CloseCall(WaveOutStreams streams, nint handle)
    {
        ArgumentNullException.ThrowIfNull(streams);
        return streams.TryRemove(handle, out WaveOutStream? stream) ? streams.Target.Close(stream) : Ok;
    }

    [UnmanagedCallersOnly]
    private static uint GetNumDevs() => Volatile.Read(ref hookStreams)!.Target.DeviceCount();

    [UnmanagedCallersOnly]
    private static uint Open(nint handle, uint device, nint format, nint callback, nint instance, uint flags) =>
        OpenCall(Volatile.Read(ref hookStreams)!, handle, device, format, callback, flags);

    [UnmanagedCallersOnly]
    private static uint PrepareHeader(nint handle, nint header, uint size) => PrepareCall(header, prepared: true);

    [UnmanagedCallersOnly]
    private static uint UnprepareHeader(nint handle, nint header, uint size) => PrepareCall(header, prepared: false);

    [UnmanagedCallersOnly]
    private static uint Write(nint handle, nint header, uint size) => WriteCall(Volatile.Read(ref hookStreams)!, handle, header);

    [UnmanagedCallersOnly]
    private static uint Reset(nint handle) => ControlCall(Volatile.Read(ref hookStreams)!, handle, static (target, stream) => target.Reset(stream));

    [UnmanagedCallersOnly]
    private static uint Pause(nint handle) => ControlCall(Volatile.Read(ref hookStreams)!, handle, static (target, stream) => target.Pause(stream));

    [UnmanagedCallersOnly]
    private static uint Restart(nint handle) => ControlCall(Volatile.Read(ref hookStreams)!, handle, static (target, stream) => target.Restart(stream));

    [UnmanagedCallersOnly]
    private static uint Close(nint handle) => CloseCall(Volatile.Read(ref hookStreams)!, handle);
}
