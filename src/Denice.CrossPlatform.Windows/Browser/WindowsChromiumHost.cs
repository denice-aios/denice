// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows part of the one CEF browser: D3D11 shared-texture frames; the shared CEF settings and switches apply
/// unchanged. Every Chromium output stream and page speech is redirected into the browser
/// mixer (<see cref="WindowsBrowserAudioRedirection"/>); no speech extension is loaded. It is registered in Windows's
/// <c>PlatformServices.Register</c>, and the browser is made over the registered host, so a caller that decorates it (a
/// test adds its own switches; the redirection proof's reference capture supplies the CEF audio handler) swaps it there.
/// </summary>
internal sealed class WindowsChromiumHost : IChromiumHost
{
    /// <summary>Initializes a new instance of the <see cref="WindowsChromiumHost"/> class.</summary>
    internal WindowsChromiumHost()
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<string> DisabledFeatures { get; } = [];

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
}
