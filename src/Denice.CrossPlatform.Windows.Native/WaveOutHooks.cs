// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The owned <see cref="IWaveOutHooks"/> adapter: the single owner of <c>winmm</c> in the native owner table. Its
/// replacements are <c>[UnmanagedCallersOnly]</c> methods that only translate each call for the target; the translation
/// itself is in the <c>internal</c> methods they forward to, so the tests drive the same path. The target is a native
/// callback slot, read only inside the replacements, which hand it to those methods. It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out only as its interface.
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

    // MMSYSERR_INVALPARAM, for a null out handle.
    private const uint InvalidParameter = 11;

    private static IWaveOutTarget? hookTarget;

    /// <summary>Initializes a new instance of the <see cref="WaveOutHooks"/> class.</summary>
    internal WaveOutHooks()
    {
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, nint> Hook(IWaveOutTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Volatile.Write(ref hookTarget, target);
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

    /// <summary><c>waveOutOpen</c>, translated: the target's new handle is written through the caller's out pointer.</summary>
    /// <param name="target">The redirection, from the replacement's slot.</param>
    /// <param name="handle">The caller's out pointer; WAVE_FORMAT_QUERY callers may pass zero.</param>
    /// <param name="device">The device.</param>
    /// <param name="format">The WAVEFORMATEX.</param>
    /// <param name="callback">The callback.</param>
    /// <param name="flags">The open flags.</param>
    /// <returns>The MMRESULT.</returns>
    internal static uint OpenCall(IWaveOutTarget target, nint handle, uint device, nint format, nint callback, uint flags)
    {
        ArgumentNullException.ThrowIfNull(target);
        uint status = target.Open(out nint opened, device, format, callback, flags);
        if (opened == 0)
        {
            return status;
        }

        if (handle == 0)
        {
            _ = target.Close(opened);
            return InvalidParameter;
        }

        *(nint*)handle = opened;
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

    /// <summary><c>waveOutWrite</c>, translated: the target takes the header's data, then the header is marked done.</summary>
    /// <param name="target">The redirection, from the replacement's slot.</param>
    /// <param name="handle">The handle.</param>
    /// <param name="header">The WAVEHDR.</param>
    /// <returns>The MMRESULT.</returns>
    internal static uint WriteCall(IWaveOutTarget target, nint handle, nint header)
    {
        ArgumentNullException.ThrowIfNull(target);
        var data = new ReadOnlySpan<byte>((void*)*(nint*)(header + DataOffset), (int)*(uint*)(header + LengthOffset));
        uint status = target.Write(handle, data);
        if (status != Ok)
        {
            return status;
        }

        *(uint*)(header + FlagsOffset) |= Done;
        target.Done(handle);
        return Ok;
    }

    [UnmanagedCallersOnly]
    private static uint GetNumDevs() => Volatile.Read(ref hookTarget)!.DeviceCount();

    [UnmanagedCallersOnly]
    private static uint Open(nint handle, uint device, nint format, nint callback, nint instance, uint flags) =>
        OpenCall(Volatile.Read(ref hookTarget)!, handle, device, format, callback, flags);

    [UnmanagedCallersOnly]
    private static uint PrepareHeader(nint handle, nint header, uint size) => PrepareCall(header, prepared: true);

    [UnmanagedCallersOnly]
    private static uint UnprepareHeader(nint handle, nint header, uint size) => PrepareCall(header, prepared: false);

    [UnmanagedCallersOnly]
    private static uint Write(nint handle, nint header, uint size) => WriteCall(Volatile.Read(ref hookTarget)!, handle, header);

    [UnmanagedCallersOnly]
    private static uint Reset(nint handle) => Volatile.Read(ref hookTarget)!.Reset(handle);

    [UnmanagedCallersOnly]
    private static uint Pause(nint handle) => Volatile.Read(ref hookTarget)!.Pause(handle);

    [UnmanagedCallersOnly]
    private static uint Restart(nint handle) => Volatile.Read(ref hookTarget)!.Restart(handle);

    [UnmanagedCallersOnly]
    private static uint Close(nint handle) => Volatile.Read(ref hookTarget)!.Close(handle);
}
