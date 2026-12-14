// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Xilium.CefGlue;

namespace Denice.Desktop.Browser;

/// <summary>Receives borrowed GPU frames. All native reads must finish during the call.</summary>
public interface IPlatformBrowserFrameSink
{
    /// <summary>Consumes a frame with CEF color format and its visible rectangle.</summary>
    /// <param name="frame">The borrowed native GPU surface, valid only during the call.</param>
    /// <param name="format">The CEF color format value.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="visibleX">The visible rectangle horizontal origin.</param>
    /// <param name="visibleY">The visible rectangle vertical origin.</param>
    /// <param name="visibleWidth">The visible rectangle width.</param>
    /// <param name="visibleHeight">The visible rectangle height.</param>
    /// <param name="popup">Whether this belongs to the popup layer.</param>
    void OnAcceleratedFrame(Handle frame, CefColorType format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup);

    /// <summary>Shows or hides the browser popup layer.</summary>
    /// <param name="visible">Whether the popup is visible.</param>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    void OnPopup(bool visible, int x, int y, int width, int height);
}
