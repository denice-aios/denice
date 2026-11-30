// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Browser;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Browser;

/// <summary>
/// Windows: every Chromium output stream and page speech is redirected into the browser mixer
/// (<see cref="WindowsAudioRedirection"/>), whose mixed output is the browser's sole audio channel, played on the default
/// render endpoint and handed to the audio sink given to Start on the main thread. The desktop owns the mixer's lifetime:
/// it starts it before Start and disposes it after Shutdown. CEF's own audio capture is not used.
/// </summary>
internal sealed partial class CefPlatformBrowser
{
    private BrowserMixer? audioMixer;
    private IPlatformBrowserAudioSink? audioSink;

    /// <summary>Creates the platform browser service whose audio goes through the given mixer.</summary>
    /// <param name="mixer">The browser mixer; the desktop starts it before Start and disposes it after Shutdown.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser Create(BrowserMixer mixer)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        return new CefPlatformBrowser { audioMixer = mixer };
    }

#if DENICE_AUDIO_REDIRECTION_PROOF
    // Proof build only: the media-element reference pass asks for CEF's own audio capture; every other browser gets none.
    private static partial CefAudioHandler? CreateAudioHandler(State owner, IPlatformBrowserAudioSink sink) => CreateReferenceAudioHandler(owner, sink);
#else
    private static partial CefAudioHandler? CreateAudioHandler(State owner, IPlatformBrowserAudioSink sink) => null;
#endif

    private static partial void ConfigurePlatform(CefSettings settings)
    {
        // The shared CEF settings and switches apply unchanged on this platform.
    }

    private static partial void ConfigureCommandLine(CefCommandLine commandLine)
    {
        // The shared CEF settings and switches apply unchanged on this platform.
    }

    private static partial void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info)
    {
        var buffer = new BrowserGpuBuffer(info.SharedTexture);
        ForwardBuffer(sink, type, info, in buffer);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Implements the shared instance partial method, which the Linux browser implements with its page speech.")]
    partial void StartSpeech(string cachePath)
    {
        // Windows page speech is redirected into the mixer with the browser audio; no speech extension is loaded.
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Implements the shared instance partial method, which the Linux browser implements with its page speech.")]
    partial void FinishSpeech()
    {
        // No speech extension was loaded.
    }

    partial void StartAudio(IPlatformBrowserAudioSink audio)
    {
        // After CefRuntime.Load and before Initialize: the redirection must be in place before CEF creates any audio stream.
#if DENICE_AUDIO_REDIRECTION_PROOF
        if (audioMixer is null && IsUnredirectedReference)
        {
            return;
        }
#endif

        BrowserMixer owned = audioMixer ?? throw new InvalidOperationException("The Windows browser requires its audio mixer; create it with CefPlatformBrowser.Create(BrowserMixer).");
        TimeProvider clock = owned.Clock ?? throw new InvalidOperationException("The browser audio output must play before the browser starts.");
        WindowsAudioRedirection.Install(owned.Core, clock);
        audioSink = audio;
    }

    partial void PumpAudio()
    {
        if (audioSink is not null)
        {
            audioMixer!.Core.DrainTo(audioSink);
        }
    }

    partial void FinishAudio()
    {
        if (audioSink is not null)
        {
            audioMixer!.Core.DrainTo(audioSink);
            audioSink.OnAudioStopped();
        }
    }
}
