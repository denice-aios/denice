// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// Redirects libcef.dll's audio by patching its own import slots, after CefRuntime.Load and before CefRuntime.Initialize:
/// its delay-load <c>CoCreateInstance</c> and <c>CoGetClassObject</c> and its WINMM wave-out imports. The MMDevice
/// enumerator Chromium creates is DENICE's over the real one, and every render client Chromium activates on any render
/// endpoint reports to the sink; a SAPI voice is created by DENICE's own <c>CoCreateInstance</c> and its output set to a
/// DENICE stream that writes to the sink; every other class is created unchanged; a class-object request for a redirected
/// class is refused through the sink; and every wave-out call goes to the wave-out target. The real functions are DENICE's
/// own, never the slots' previous values, which may be unresolved delay-load thunks.
/// </summary>
public interface ICefAudioImports
{
    /// <summary>Patches libcef.dll's audio imports; once per process (a later call replaces the targets).</summary>
    /// <param name="sink">Where redirected audio, refusals, failures and the trace go.</param>
    /// <param name="waveOut">What answers the redirected wave-out calls.</param>
    /// <exception cref="InvalidOperationException">libcef.dll is not loaded, or an import slot could not be patched.</exception>
    void Redirect(ICefAudioSink sink, IWaveOutTarget waveOut);
}
