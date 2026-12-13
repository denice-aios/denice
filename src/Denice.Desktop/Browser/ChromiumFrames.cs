// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Xilium.CefGlue;

namespace Denice.Desktop.Browser;

/// <summary>Hands one accelerated CEF frame's borrowed buffer, its format and its visible rectangle to the frame sink.</summary>
public static class ChromiumFrames
{
    /// <summary>Forwards a frame's buffer with the format, coded size and visible rectangle CEF reported.</summary>
    /// <param name="sink">The synchronous GPU consumer.</param>
    /// <param name="type">The view or popup layer.</param>
    /// <param name="info">CEF's borrowed paint information.</param>
    /// <param name="frame">The borrowed buffer the OS read from <paramref name="info"/>, built for this paint callback only.</param>
    public static void Forward(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info, Handle frame)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(info);
        var visible = info.Extra.VisibleRectangle;
        sink.OnAcceleratedFrame(frame, (int)info.Format, info.Extra.CodedSize.Width, info.Extra.CodedSize.Height, visible.X, visible.Y, visible.Width, visible.Height, type == CefPaintElementType.Popup);
    }
}
