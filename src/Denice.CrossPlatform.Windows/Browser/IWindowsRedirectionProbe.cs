// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Audio;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows browser-audio redirection's client probe (core-layering design §7): what the audio redirection proof
/// (Denice.CrossPlatform.Windows.Proof) observes of each redirected WASAPI client, beyond the trace every OS reports
/// through <see cref="IAudioTrace"/>. Production registers <see cref="WindowsRedirectionProbe"/>, which observes nothing; a
/// proof run swaps its own in through the lookup. Each client is named by its queue, the client's own plain state, so the
/// probe keeps whatever it observes of a client against that queue. (The proof's import diagnostics and virtual endpoint
/// are the native library's import probe.)
/// </summary>
internal interface IWindowsRedirectionProbe
{
    /// <summary>A redirected WASAPI client was created.</summary>
    /// <param name="device">The endpoint id the client was activated on.</param>
    /// <param name="client">The client's queue.</param>
    void OnClientCreated(string device, RedirectedRing client);

    /// <summary>Chromium stopped a client.</summary>
    /// <param name="client">The client's queue.</param>
    void OnClientStopped(RedirectedRing client);

    /// <summary>Chromium reset a client; its queue is still intact.</summary>
    /// <param name="client">The client's queue.</param>
    void OnClientReset(RedirectedRing client);

    /// <summary>Chromium released one buffer of a client, as planar stereo.</summary>
    /// <param name="client">The client's queue.</param>
    /// <param name="left">The left channel.</param>
    /// <param name="right">The right channel.</param>
    void OnClientReleased(RedirectedRing client, ReadOnlySpan<float> left, ReadOnlySpan<float> right);

    /// <summary>A client answered IAudioClock::GetPosition.</summary>
    /// <param name="client">The client's queue.</param>
    /// <param name="position">The position reported.</param>
    /// <param name="counter">The QPC counter reported, in 100 ns units.</param>
    void OnClientPosition(RedirectedRing client, long position, long counter);
}
