// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// What the audio redirection proof (Denice.CrossPlatform.Windows.Proof, test code) adds to the import redirection
/// (core-layering design §7): it sees libcef.dll's import slots once they are patched, and supplies the endpoints the
/// redirecting enumerator wraps. Production registers <see cref="NoCefImportsProbe"/>; a proof run swaps its own in
/// through the lookup.
/// </summary>
internal interface ICefImportsProbe
{
    /// <summary>Sees libcef.dll's import slots once the redirection has patched them; the proof patches its diagnostics.</summary>
    /// <param name="cef">libcef.dll's import slots.</param>
    void OnInstalled(PeImports cef);

    /// <summary>
    /// The audio endpoint source: the enumerator the redirecting enumerator wraps. Production uses the system's MMDevice
    /// enumerator unchanged; the proof supplies a virtual render endpoint on hosts that have none.
    /// </summary>
    /// <param name="system">The system's MMDevice enumerator.</param>
    /// <param name="sink">The redirection's sink, which a supplied endpoint's clients report to.</param>
    /// <returns>The enumerator to wrap.</returns>
    IMMDeviceEnumerator Endpoints(IMMDeviceEnumerator system, ICefAudioSink sink);
}
