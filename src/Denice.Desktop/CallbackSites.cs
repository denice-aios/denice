// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Failures;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.Desktop;

/// <summary>
/// The native callback sites and the exception types each one documents (core-layering design §4, the per-site table).
/// Each callback records through its run's recorder with <c>catch (Exception e) when (failures.Record(site, e))</c>: a
/// documented type is recorded as expected, any other non-fatal type as an unexpected failure, and a fatal type is not
/// caught. Browser frame, X11 error and window procedure sites report to the graphics recorder; the others to the audio one.
/// </summary>
internal static class CallbackSites
{
    /// <summary>Chromium's accelerated paint, forwarded to the desktop's frame import.</summary>
    internal static readonly CallbackSite BrowserFrame = CallbackSite.Create(nameof(BrowserFrame), typeof(BrowserFrameException), typeof(ObjectDisposedException));

    /// <summary>The mixer's own output: the Core Audio render, the Pulse write request, the ALSA thread, the WASAPI event.</summary>
    internal static readonly CallbackSite MixerRender = CallbackSite.Create(nameof(MixerRender), typeof(AudioDeviceException), typeof(ObjectDisposedException));

    /// <summary>
    /// The browser audio redirection: the AUHAL/AudioConverter, Pulse/ALSA, and WASAPI/SAPI/wave-out replacements; the COM
    /// failure applies on Windows.
    /// </summary>
    internal static readonly CallbackSite Redirection = CallbackSite.Create(nameof(Redirection), typeof(RedirectionException), typeof(ObjectDisposedException), typeof(COMException));

    /// <summary>Page speech: the AVSpeechSynthesizer replacements and the speech that reaches the mixer.</summary>
    internal static readonly CallbackSite SpeechHook = CallbackSite.Create(nameof(SpeechHook), typeof(RedirectionException), typeof(ObjectDisposedException));

    /// <summary>The X error handler installed during desktop startup; its error is data, so no type is documented.</summary>
    internal static readonly CallbackSite X11Error = CallbackSite.Create(nameof(X11Error));

    /// <summary>The desktop window's procedure.</summary>
    internal static readonly CallbackSite WindowProcedure = CallbackSite.Create(nameof(WindowProcedure), typeof(ObjectDisposedException));
}
