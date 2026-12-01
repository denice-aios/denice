// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows browser-audio redirection's probe (core-layering design §7): what the audio redirection proof
/// (Denice.CrossPlatform.Windows.Proof) adds to the shipped redirection, beyond the trace every OS reports through
/// <see cref="AudioTrace"/>. Production uses <see cref="WindowsRedirectionProbe.None"/>, which adds nothing.
/// </summary>
internal interface IWindowsRedirectionProbe
{
    /// <summary>Sees libcef.dll's import slots once the redirection has patched them; the proof patches its diagnostics.</summary>
    /// <param name="cef">libcef.dll's import slots.</param>
    void OnInstalled(PeImports cef);

    /// <summary>
    /// The audio endpoint source: the enumerator the redirecting enumerator wraps. Production uses the system's MMDevice
    /// enumerator unchanged; the proof supplies a virtual render endpoint on hosts that have none.
    /// </summary>
    /// <param name="system">The system's MMDevice enumerator.</param>
    /// <param name="clock">The injected clock.</param>
    /// <returns>The enumerator to wrap.</returns>
    IMMDeviceEnumerator Endpoints(IMMDeviceEnumerator system, TimeProvider clock);

    /// <summary>Observes one redirected WASAPI client from its creation.</summary>
    /// <param name="device">The endpoint id the client was activated on.</param>
    /// <param name="ring">The client's queue.</param>
    /// <param name="clock">The injected clock.</param>
    /// <returns>The observer, or <see langword="null"/> for none.</returns>
    IRedirectedClientObserver? ObserveClient(string device, RedirectedRing ring, TimeProvider clock);
}
