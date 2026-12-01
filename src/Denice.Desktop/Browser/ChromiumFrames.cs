// Copyright (c) Denice.ai. All rights reserved.

using Xilium.CefGlue;

namespace Denice.Desktop.Browser;

/// <summary>Hands one accelerated CEF frame's borrowed buffer, its format and its visible rectangle to the frame sink.</summary>
internal static class ChromiumFrames
{
    /// <summary>Forwards a frame whose buffer is one shared texture (a macOS IOSurface, a Windows D3D11 shared handle).</summary>
    /// <param name="sink">The synchronous GPU consumer.</param>
    /// <param name="type">The view or popup layer.</param>
    /// <param name="info">CEF's borrowed paint information.</param>
    internal static void ForwardSharedTexture(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var buffer = new BrowserGpuBuffer(info.SharedTexture);
        Forward(sink, type, info, in buffer);
    }

    /// <summary>Forwards a frame's buffer with the format, coded size and visible rectangle CEF reported.</summary>
    /// <param name="sink">The synchronous GPU consumer.</param>
    /// <param name="type">The view or popup layer.</param>
    /// <param name="info">CEF's borrowed paint information.</param>
    /// <param name="buffer">The borrowed buffer the OS read from <paramref name="info"/>.</param>
    internal static void Forward(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info, scoped in BrowserGpuBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(info);
        var visible = info.Extra.VisibleRectangle;
        sink.OnAcceleratedFrame(in buffer, (int)info.Format, info.Extra.CodedSize.Width, info.Extra.CodedSize.Height, visible.X, visible.Y, visible.Width, visible.Height, type == CefPaintElementType.Popup);
    }
}
