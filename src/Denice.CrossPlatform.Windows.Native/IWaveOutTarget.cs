// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// What the replacements for libcef.dll's WINMM wave-out imports hand each call to (<see cref="IWaveOutHooks"/>). The
/// replacements translate the WAVEHDR and the out handle; the per-OS redirection implements this target with no pointers.
/// It must not let an exception escape, because Chromium calls it across the native ABI.
/// </summary>
internal interface IWaveOutTarget
{
    /// <summary><c>waveOutGetNumDevs</c>.</summary>
    /// <returns>The device count.</returns>
    uint DeviceCount();

    /// <summary><c>waveOutOpen</c>.</summary>
    /// <param name="handle">Receives the new handle; zero when the call opens nothing (a format query or a refusal).</param>
    /// <param name="device">The device.</param>
    /// <param name="format">The WAVEFORMATEX, borrowed for the call.</param>
    /// <param name="callback">The callback (an event handle with CALLBACK_EVENT).</param>
    /// <param name="flags">The open flags.</param>
    /// <returns>The MMRESULT.</returns>
    uint Open(out nint handle, uint device, nint format, nint callback, uint flags);

    /// <summary><c>waveOutWrite</c>: the header's data, borrowed for the call.</summary>
    /// <param name="handle">The handle.</param>
    /// <param name="data">The header's bytes.</param>
    /// <returns>The MMRESULT; only MMSYSERR_NOERROR marks the header done.</returns>
    uint Write(nint handle, ReadOnlySpan<byte> data);

    /// <summary>A written header was marked done (WHDR_DONE); its completion can be signalled now.</summary>
    /// <param name="handle">The handle.</param>
    void Done(nint handle);

    /// <summary><c>waveOutReset</c>.</summary>
    /// <param name="handle">The handle.</param>
    /// <returns>The MMRESULT.</returns>
    uint Reset(nint handle);

    /// <summary><c>waveOutPause</c>.</summary>
    /// <param name="handle">The handle.</param>
    /// <returns>The MMRESULT.</returns>
    uint Pause(nint handle);

    /// <summary><c>waveOutRestart</c>.</summary>
    /// <param name="handle">The handle.</param>
    /// <returns>The MMRESULT.</returns>
    uint Restart(nint handle);

    /// <summary><c>waveOutClose</c>.</summary>
    /// <param name="handle">The handle.</param>
    /// <returns>The MMRESULT.</returns>
    uint Close(nint handle);
}
