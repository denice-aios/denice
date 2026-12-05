// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

/// <summary>
/// The macOS GPU windows: each one AppKit window whose content view is backed by a <c>CAMetalLayer</c>, the Metal device
/// and command queue that present it, and the Skia GPU context that draws on that device. A window's native objects are
/// its <see cref="MetalWindowState"/>, which <see cref="Open"/> returns and every other member takes. It is the only way
/// the desktop reaches Metal, Core Animation, IOSurface import, or the Skia GPU context, so the desktop's own logic
/// (sizing, aspect fit, popup state, input mapping, surface recreation) runs against a fake on any machine.
/// </summary>
internal interface IMetalWindow
{
    /// <summary>Gets the timing of the latest shared-surface copy's steps, for the stall trace (diagnostic).</summary>
    string? LastCopyTiming => null;

    /// <summary>
    /// Takes the latest completed GPU probe (a 4 KB blit on its own queue, committed with each present, never waited for):
    /// how long ago it was committed and how long the GPU took to finish it, in milliseconds; null if none completed since
    /// the last take (diagnostic).
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="ago">How long ago the probe was committed.</param>
    /// <param name="took">How long the GPU took to finish it.</param>
    /// <returns>Whether a probe completed since the last take.</returns>
    bool TryTakeGpuProbe(MetalWindowState window, out TimeSpan ago, out TimeSpan took)
    {
        ago = took = TimeSpan.Zero;
        return false;
    }

    /// <summary>Opens a window on screen with its Metal device, layer and Skia context.</summary>
    /// <param name="title">The window title.</param>
    /// <param name="width">The initial content width in points.</param>
    /// <param name="height">The initial content height in points.</param>
    /// <returns>The window, closed with <see cref="Close"/>.</returns>
    MetalWindowState Open(string title, int width, int height);

    /// <summary>Waits for the GPU, then closes the window and releases its Skia context, layer, queue and device; once.</summary>
    /// <param name="window">The window.</param>
    void Close(MetalWindowState window);

    /// <summary>Gets a value indicating whether the window is still on screen.</summary>
    /// <param name="window">The window.</param>
    /// <returns>Whether it is visible.</returns>
    bool IsVisible(MetalWindowState window);

    /// <summary>Gets the content view's current size in points and the window's backing scale factor.</summary>
    /// <param name="window">The window.</param>
    /// <returns>The geometry.</returns>
    WindowGeometry Geometry(MetalWindowState window);

    /// <summary>Creates an offscreen BGRA premultiplied surface on the window's GPU context.</summary>
    /// <param name="window">The window.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The surface, owned by the caller and disposed before the window closes.</returns>
    SKSurface CreateSurface(MetalWindowState window, int width, int height);

    /// <summary>
    /// Imports a borrowed IOSurface as a GPU image for the duration of <paramref name="draw"/>, then waits for the GPU to
    /// finish reading it, because its owner may reuse it as soon as this call returns.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="surface">The borrowed IOSurface.</param>
    /// <param name="colorType">The surface's pixel layout: BGRA or RGBA, eight bits per channel.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="draw">Draws the imported image.</param>
    void DrawFromSharedSurface(MetalWindowState window, nint surface, SKColorType colorType, int width, int height, Action<SKImage> draw);

    /// <summary>
    /// Wraps a BGRA IOSurface as a GPU render target for the duration of <paramref name="draw"/>, then flushes and waits for
    /// the GPU to finish writing it.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="surface">The IOSurface to render into.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="draw">Draws into the target canvas.</param>
    void DrawToSharedSurface(MetalWindowState window, nint surface, int width, int height, Action<SKCanvas> draw);

    /// <summary>
    /// Sizes the layer's drawable, draws into the next drawable and presents it. Returns <see langword="false"/> without
    /// drawing when Core Animation has no drawable available.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="width">The drawable pixel width.</param>
    /// <param name="height">The drawable pixel height.</param>
    /// <param name="draw">Draws into the drawable's canvas.</param>
    /// <returns>Whether a frame was presented.</returns>
    bool Present(MetalWindowState window, int width, int height, Action<SKCanvas> draw);

    /// <summary>Waits until the GPU has completed all work submitted for the window.</summary>
    /// <param name="window">The window.</param>
    void WaitForGpu(MetalWindowState window);

    /// <summary>Sets the window title.</summary>
    /// <param name="window">The window.</param>
    /// <param name="title">The title.</param>
    void SetTitle(MetalWindowState window, string title);

    /// <summary>Gets a value indicating whether a Cocoa event belongs to the window.</summary>
    /// <param name="window">The window.</param>
    /// <param name="evt">The Cocoa event.</param>
    /// <returns>Whether the event's window is this window.</returns>
    bool OwnsEvent(MetalWindowState window, nint evt);

    /// <summary>Reads a Cocoa event's <c>NSEventType</c>.</summary>
    /// <param name="evt">The Cocoa event.</param>
    /// <returns>The event type.</returns>
    int EventType(nint evt);

    /// <summary>Reads a Cocoa mouse event's location in window points, origin at the bottom left.</summary>
    /// <param name="evt">The Cocoa event.</param>
    /// <returns>The location.</returns>
    WindowPoint EventLocation(nint evt);

    /// <summary>Reads a Cocoa mouse-button event's click count; only valid for button events.</summary>
    /// <param name="evt">The Cocoa event.</param>
    /// <returns>The click count.</returns>
    int ClickCount(nint evt);
}
