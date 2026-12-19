// Copyright (c) Denice.ai. All rights reserved.

using Xilium.CefGlue;

namespace Denice.Desktop.Native;

/// <summary>
/// What receives one browser's CEF render calls, through the render handler <see cref="ICefRuntimeLoader"/> makes. A CPU
/// paint's pixels arrive as a span over the buffer CEF lends, valid only during the call.
/// </summary>
public interface ICefPaintTarget
{
    /// <summary>Gets the view's rectangle, in view coordinates.</summary>
    /// <returns>The rectangle.</returns>
    CefRectangle GetViewRect();

    /// <summary>Called when a popup is shown or hidden.</summary>
    /// <param name="show">Whether the popup is shown.</param>
    void OnPopupShow(bool show);

    /// <summary>Called when the popup moves or resizes.</summary>
    /// <param name="rect">The popup's rectangle, in view coordinates.</param>
    void OnPopupSize(CefRectangle rect);

    /// <summary>Called when CEF paints into CPU memory.</summary>
    /// <param name="type">The element painted.</param>
    /// <param name="pixels">The BGRA pixels, <paramref name="width"/> × <paramref name="height"/>; valid only during the call.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    void OnPaint(CefPaintElementType type, ReadOnlySpan<byte> pixels, int width, int height);

    /// <summary>Called when CEF paints into a shared GPU texture.</summary>
    /// <param name="type">The element painted.</param>
    /// <param name="info">The texture CEF lends for the call.</param>
    void OnAcceleratedPaint(CefPaintElementType type, CefAcceleratedPaintInfo info);
}
