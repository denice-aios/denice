// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.Desktop.Browser;

/// <summary>
/// One OS's redirection of every Chromium output stream (and, where speech travels with the audio, page speech) into the
/// browser mixer: Core Audio units and AVSpeechSynthesizer on macOS, WASAPI clients, SAPI and wave-out on Windows,
/// PulseAudio and ALSA streams on Linux. One class per OS, installed once per process by the browser after CefRuntime.Load
/// and before CefRuntime.Initialize, so no Chromium stream exists before it.
/// </summary>
internal interface IBrowserAudioRedirection
{
    /// <summary>Gets the redirected Chromium streams still open; after CEF shutdown any would mean Chromium audio outlived CEF.</summary>
    int OpenStreams { get; }

    /// <summary>Redirects Chromium's output into the started mixer core, once per process.</summary>
    /// <param name="core">The started mixer core every redirected stream joins.</param>
    /// <param name="clock">The clock the mixer started on.</param>
    void Install(MixerCore core, TimeProvider clock);
}
