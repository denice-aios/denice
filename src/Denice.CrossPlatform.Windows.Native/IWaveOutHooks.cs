// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The WINMM wave-out replacements (<c>winmm</c>): the one owner of the wave-out ABI in the native owner table. Chromium's
/// wave-out calls are answered entirely by DENICE, so no real WINMM function is called; the replacements only translate
/// each call (the out handle, the WAVEHDR's data, length and flags) for an <see cref="IWaveOutTarget"/>.
/// </summary>
internal interface IWaveOutHooks
{
    /// <summary>Builds the replacements, which hand every call to <paramref name="target"/>. One target per process: a
    /// later call replaces it.</summary>
    /// <param name="target">The target.</param>
    /// <returns>Each replacement function's address, keyed by its WINMM export name (such as <c>waveOutOpen</c>).</returns>
    IReadOnlyDictionary<string, nint> Hook(IWaveOutTarget target);
}
