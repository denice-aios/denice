// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows part of the one CEF browser: D3D11 shared-texture frames; the shared CEF settings and switches apply
/// unchanged. Every Chromium output stream and page speech is redirected into the browser
/// mixer (<see cref="WindowsBrowserAudioRedirection"/>); no speech extension is loaded.
/// </summary>
internal sealed class WindowsChromiumHost : IChromiumHost
{
    private WindowsChromiumHost()
    {
    }

    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings)
    {
        // The shared CEF settings apply unchanged on this platform.
    }

    /// <inheritdoc />
    public void ConfigureCommandLine(CefCommandLine commandLine)
    {
        // The shared Chromium switches apply unchanged on this platform.
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) =>
        ChromiumFrames.ForwardSharedTexture(sink, type, info);

    /// <summary>Creates the Windows part of the browser, for a caller that decorates it (a test adds its own switches; the
    /// redirection proof's reference capture supplies the CEF audio handler).</summary>
    /// <returns>The host.</returns>
    internal static IChromiumHost CreateHost() => new WindowsChromiumHost();

    /// <summary>Creates the Windows browser whose audio and page speech go through the given mixer.</summary>
    /// <param name="mixer">The browser mixer; the desktop starts it before the browser starts and disposes it after CEF shutdown.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser(BrowserMixer mixer) => CreateBrowser(CreateHost(), mixer);

    /// <summary>Creates the Windows browser over a host from <see cref="CreateHost"/>, its audio and page speech through the given mixer.</summary>
    /// <param name="host">The host, as created or decorated.</param>
    /// <param name="mixer">The browser mixer; the desktop starts it before the browser starts and disposes it after CEF shutdown.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser(IChromiumHost host, BrowserMixer mixer) =>
        CefPlatformBrowser.Create(host, ServiceLookup.Get<NoPageSpeech>(), RedirectedBrowserAudio.Create(mixer, WindowsBrowserAudioRedirection.Create()));
}
