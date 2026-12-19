// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// What answers libcef.dll's redirected WINMM wave-out calls (<see cref="ICefAudioImports.Redirect"/>), with no pointers.
/// The owner gives each wave-out handle Chromium opens one <see cref="Handle"/>, made for the open and kept until the close;
/// every call on that handle reaches this target with the same handle, so the target may key by it. The owner keeps the
/// handle number Chromium holds, reads the WAVEHDR, marks a written header done, and signals the handle's completion event
/// (<c>CALLBACK_EVENT</c>) after each write; a call on a handle Chromium never opened is answered by the owner. Members run
/// on Chromium's threads.
/// </summary>
public interface IWaveOutTarget
{
    /// <summary><c>waveOutGetNumDevs</c>.</summary>
    /// <returns>The device count.</returns>
    uint DeviceCount();

    /// <summary>
    /// <c>waveOutOpen</c>. The stream is open, and later calls name it, only when the result is <c>MMSYSERR_NOERROR</c> and
    /// <paramref name="flags"/> holds no <c>WAVE_FORMAT_QUERY</c>; otherwise the handle is dropped.
    /// </summary>
    /// <param name="stream">The handle the owner made for this open.</param>
    /// <param name="device">The device.</param>
    /// <param name="format">The format Chromium asks for.</param>
    /// <param name="flags">The open flags.</param>
    /// <returns>The MMRESULT.</returns>
    uint Open(Handle stream, uint device, WaveFormat format, uint flags);

    /// <summary><c>waveOutWrite</c>: the header's data, borrowed for the call.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="data">The header's bytes.</param>
    /// <returns>The MMRESULT; only <c>MMSYSERR_NOERROR</c> marks the header done.</returns>
    uint Write(Handle stream, ReadOnlySpan<byte> data);

    /// <summary><c>waveOutReset</c>.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The MMRESULT.</returns>
    uint Reset(Handle stream);

    /// <summary><c>waveOutPause</c>.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The MMRESULT.</returns>
    uint Pause(Handle stream);

    /// <summary><c>waveOutRestart</c>.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The MMRESULT.</returns>
    uint Restart(Handle stream);

    /// <summary><c>waveOutClose</c>. The handle is not used again.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The MMRESULT.</returns>
    uint Close(Handle stream);
}
