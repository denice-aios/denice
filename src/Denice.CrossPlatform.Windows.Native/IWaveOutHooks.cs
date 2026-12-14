// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The WINMM wave-out replacements (<c>winmm</c>): the one owner of the wave-out ABI in the native owner table. Chromium's
/// wave-out calls are answered entirely by DENICE, so no real WINMM function is called; the replacements number the
/// handles, read the format and the WAVEHDR, mark written headers done and signal each handle's completion event, and hand
/// every call to an <see cref="IWaveOutTarget"/> with one handle per wave-out handle.
/// </summary>
internal interface IWaveOutHooks
{
    /// <summary>Builds the replacements, which hand every call to <paramref name="target"/>. One target per process: a
    /// later call replaces it, and the handles the earlier target opened are forgotten.</summary>
    /// <param name="target">The target.</param>
    /// <returns>Each replacement function's address, keyed by its WINMM export name (such as <c>waveOutOpen</c>).</returns>
    IReadOnlyDictionary<string, nint> Hook(IWaveOutTarget target);
}
