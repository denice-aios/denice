// Copyright (c) Denice.ai. All rights reserved.

using Xilium.CefGlue;

namespace Denice.Desktop.Native;

/// <summary>
/// One browser's CEF render handler: forwards each render call to its <see cref="ICefPaintTarget"/>, a CPU paint's pixel
/// buffer as a span the CEF library's owner reads (<see cref="CefRuntimeLoader.Pixels"/>). Windowless rendering asks for no
/// accessibility handler or screen information, and the scroll offset and IME composition range are not followed.
/// </summary>
/// <param name="target">What receives the render calls.</param>
internal sealed class CefPaintHandler(ICefPaintTarget target) : CefRenderHandler
{
    /// <inheritdoc />
    protected override CefAccessibilityHandler GetAccessibilityHandler() => null!;

    /// <inheritdoc />
    protected override void GetViewRect(CefBrowser browser, out CefRectangle rect) => rect = target.GetViewRect();

    /// <inheritdoc />
    protected override bool GetScreenInfo(CefBrowser browser, CefScreenInfo screenInfo) => false;

    /// <inheritdoc />
    protected override void OnPopupShow(CefBrowser browser, bool show) => target.OnPopupShow(show);

    /// <inheritdoc />
    protected override void OnPopupSize(CefBrowser browser, CefRectangle rect) => target.OnPopupSize(rect);

    /// <inheritdoc />
    protected override void OnPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, nint buffer, int width, int height) =>
        target.OnPaint(type, CefRuntimeLoader.Pixels(buffer, width, height), width, height);

    /// <inheritdoc />
    protected override void OnAcceleratedPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, CefAcceleratedPaintInfo info) =>
        target.OnAcceleratedPaint(type, info);

    /// <inheritdoc />
    protected override void OnScrollOffsetChanged(CefBrowser browser, double x, double y)
    {
    }

    /// <inheritdoc />
    protected override void OnImeCompositionRangeChanged(CefBrowser browser, CefRange selectedRange, CefRectangle[] characterBounds)
    {
    }
}
