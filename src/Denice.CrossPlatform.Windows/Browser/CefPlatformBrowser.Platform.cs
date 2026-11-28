// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Browser;

/// <summary>Supplies platform startup and borrowed frame metadata to the shared CEF lifecycle.</summary>
internal sealed partial class CefPlatformBrowser
{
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
}
