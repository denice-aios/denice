// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

/// <summary>
/// The macOS GPU window: one AppKit window whose content view is backed by a <c>CAMetalLayer</c>, the Metal device and
/// command queue that present it, and the Skia GPU context that draws on that device. It is the only way the desktop
/// reaches Metal, Core Animation, IOSurface import, or the Skia GPU context, so the desktop's own logic (sizing,
/// aspect fit, popup state, input mapping, surface recreation) runs against a fake on any machine.
/// </summary>
internal interface IMetalWindow : IDisposable
{
    /// <summary>Gets a value indicating whether the window is still on screen.</summary>
    bool IsVisible { get; }

    /// <summary>Gets the content view's current size in points and the window's backing scale factor.</summary>
    WindowGeometry Geometry { get; }

    /// <summary>Creates an offscreen BGRA premultiplied surface on the GPU context.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The surface, owned by the caller and disposed before this window.</returns>
    SKSurface CreateSurface(int width, int height);

    /// <summary>
    /// Imports a borrowed IOSurface as a GPU image for the duration of <paramref name="draw"/>, then waits for the GPU to
    /// finish reading it, because its owner may reuse it as soon as this call returns.
    /// </summary>
    /// <param name="surface">The borrowed IOSurface.</param>
    /// <param name="colorType">The surface's pixel layout: BGRA or RGBA, eight bits per channel.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="draw">Draws the imported image.</param>
    void DrawFromSharedSurface(nint surface, SKColorType colorType, int width, int height, Action<SKImage> draw);

    /// <summary>
    /// Wraps a BGRA IOSurface as a GPU render target for the duration of <paramref name="draw"/>, then flushes and waits for
    /// the GPU to finish writing it.
    /// </summary>
    /// <param name="surface">The IOSurface to render into.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="draw">Draws into the target canvas.</param>
    void DrawToSharedSurface(nint surface, int width, int height, Action<SKCanvas> draw);

    /// <summary>
    /// Sizes the layer's drawable, draws into the next drawable and presents it. Returns <see langword="false"/> without
    /// drawing when Core Animation has no drawable available.
    /// </summary>
    /// <param name="width">The drawable pixel width.</param>
    /// <param name="height">The drawable pixel height.</param>
    /// <param name="draw">Draws into the drawable's canvas.</param>
    /// <returns>Whether a frame was presented.</returns>
    bool Present(int width, int height, Action<SKCanvas> draw);

    /// <summary>Waits until the GPU has completed all submitted work.</summary>
    void WaitForGpu();

    /// <summary>Sets the window title.</summary>
    /// <param name="title">The title.</param>
    void SetTitle(string title);

    /// <summary>Gets a value indicating whether a Cocoa event belongs to this window.</summary>
    /// <param name="evt">The Cocoa event.</param>
    /// <returns>Whether the event's window is this window.</returns>
    bool OwnsEvent(nint evt);

    /// <summary>Reads a Cocoa event's <c>NSEventType</c>.</summary>
    /// <param name="evt">The Cocoa event.</param>
    /// <returns>The event type.</returns>
    int EventType(nint evt);

    /// <summary>Reads a Cocoa mouse event's location in window points, origin at the bottom left.</summary>
    /// <param name="evt">The Cocoa event.</param>
    /// <returns>The location.</returns>
    WindowPoint EventLocation(nint evt);

    /// <summary>SPIKE: posts a mouse NSEvent (1 down, 2 up, 5 moved) into the app's own Cocoa queue at a window point.</summary>
    void PostMouse(double x, double y, int type) => throw new NotSupportedException();

    /// <summary>SPIKE: posts a key NSEvent (down or up) into the app's own Cocoa queue.</summary>
    void PostKey(bool down, ushort keyCode, string characters, string unmodified, nuint flags) => throw new NotSupportedException();

    /// <summary>SPIKE: reads a key event's code, characters and modifier flags.</summary>
    (int KeyCode, string Characters, string Unmodified, int Flags) KeyInfo(nint evt) => throw new NotSupportedException();

    /// <summary>SPIKE: sets NSApp's appearance ("light", "dark", or "system").</summary>
    void SetAppearance(string mode) => throw new NotSupportedException();

    /// <summary>Reads a Cocoa mouse-button event's click count; only valid for button events.</summary>
    /// <param name="evt">The Cocoa event.</param>
    /// <returns>The click count.</returns>
    int ClickCount(nint evt);
}
