// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.MacOS.Native.Hardware.Recording;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>
/// The macOS GPU windows: each one AppKit window whose content view is backed by a <c>CAMetalLayer</c>, the Metal device
/// and command queue that present it, and the Skia GPU context that draws on that device; and, on that device, an import
/// side (a second queue and Skia context), owned pictures and GPU signals that hand pictures between two threads. A
/// window's native objects are its <see cref="MetalWindowState"/>, which <see cref="Open"/> returns as an opaque
/// <see cref="Handle"/> (an <see cref="OpenMetalWindow"/>) and every other member takes back; the import side and the
/// signals are handed out the same way. It is the only way the desktop reaches Metal, Core Animation, IOSurface import, or the Skia GPU contexts, so the
/// desktop's own logic (sizing, aspect fit, popup state, input mapping, surface recreation) runs against a fake on any
/// machine.
/// </summary>
public interface IMetalWindow
{
    /// <summary>Opens a window on screen with its Metal device, layer and Skia context.</summary>
    /// <param name="title">The window title.</param>
    /// <param name="width">The initial content width in points.</param>
    /// <param name="height">The initial content height in points.</param>
    /// <returns>The window, closed with <see cref="Close"/>.</returns>
    Handle Open(string title, int width, int height);

    /// <summary>Waits for the GPU, then closes the window and releases its Skia context, layer, queue and device; once.</summary>
    /// <param name="window">The window.</param>
    void Close(Handle window);

    /// <summary>Gets a value indicating whether the window is still on screen.</summary>
    /// <param name="window">The window.</param>
    /// <returns>Whether it is visible.</returns>
    bool IsVisible(Handle window);

    /// <summary>Gets the content view's current size in points and the window's backing scale factor.</summary>
    /// <param name="window">The window.</param>
    /// <returns>The geometry.</returns>
    WindowGeometry Geometry(Handle window);

    /// <summary>Creates an offscreen BGRA premultiplied surface on the window's GPU context.</summary>
    /// <param name="window">The window.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The surface, owned by the caller and disposed before the window closes.</returns>
    SKSurface CreateSurface(Handle window, int width, int height);

    /// <summary>
    /// Sizes the layer's drawable, draws into the next drawable and presents it. Returns <see langword="false"/> without
    /// drawing when Core Animation has no drawable available.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="width">The drawable pixel width.</param>
    /// <param name="height">The drawable pixel height.</param>
    /// <param name="draw">Draws into the drawable's canvas.</param>
    /// <returns>Whether a frame was presented.</returns>
    bool Present(Handle window, int width, int height, Action<SKCanvas> draw);

    /// <summary>
    /// Opens the window's import side: a second command queue on the window's device with its own Skia GPU context, so
    /// waiting for an import never waits for the window's draw work.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <returns>The import side, closed with <see cref="CloseImport"/> before the window closes.</returns>
    Handle OpenImport(Handle window);

    /// <summary>Waits for the import side's own GPU work, then releases its Skia context and queue; once.</summary>
    /// <param name="import">The import side.</param>
    void CloseImport(Handle import);

    /// <summary>Creates a picture: a BGRA, GPU-private texture on the window's device that can be rendered into and read.</summary>
    /// <param name="window">The window.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The picture, released with <see cref="ReleasePicture"/> before the window closes.</returns>
    MetalPicture CreatePicture(Handle window, int width, int height);

    /// <summary>Releases a picture's texture.</summary>
    /// <param name="picture">The picture.</param>
    void ReleasePicture(MetalPicture picture);

    /// <summary>
    /// Wraps a picture as a render target on the import side's context for the duration of <paramref name="draw"/>, then
    /// flushes and waits for the import side's own GPU work only.
    /// </summary>
    /// <param name="import">The import side.</param>
    /// <param name="picture">The picture to render into.</param>
    /// <param name="draw">Draws into the picture's canvas.</param>
    void DrawToPicture(Handle import, MetalPicture picture, Action<SKCanvas> draw);

    /// <summary>Wraps a picture as a GPU image on the window's own (draw) context, without copying or waiting.</summary>
    /// <param name="window">The window.</param>
    /// <param name="picture">The picture.</param>
    /// <returns>The image, owned by the caller and disposed before the picture is released.</returns>
    SKImage WrapPicture(Handle window, MetalPicture picture);

    /// <summary>Creates a GPU signal: a shared event on the window's device whose value starts at zero.</summary>
    /// <param name="window">The window.</param>
    /// <returns>The signal, released with <see cref="ReleaseSignal"/> before the window closes.</returns>
    Handle CreateSignal(Handle window);

    /// <summary>Releases a signal's shared event.</summary>
    /// <param name="signal">The signal.</param>
    void ReleaseSignal(Handle signal);

    /// <summary>
    /// Submits the draw context's recorded work, then commits a command buffer on the window's draw queue that sets the
    /// signal to <paramref name="value"/> once all of it completes; does not wait.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="signal">The signal.</param>
    /// <param name="value">The value to set.</param>
    void Signal(Handle window, Handle signal, ulong value);

    /// <summary>Reads the value the GPU last set on a signal, without waiting.</summary>
    /// <param name="signal">The signal.</param>
    /// <returns>The value.</returns>
    ulong SignaledValue(Handle signal);

    /// <summary>Waits until the GPU has completed all work submitted for the window.</summary>
    /// <param name="window">The window.</param>
    void WaitForGpu(Handle window);

    /// <summary>Sets the window title.</summary>
    /// <param name="window">The window.</param>
    /// <param name="title">The title.</param>
    void SetTitle(Handle window, string title);

    /// <summary>Gets a value indicating whether a Cocoa event belongs to the window.</summary>
    /// <param name="window">The window.</param>
    /// <param name="evt">The Cocoa event, from <see cref="IAppKitApplication.NextEvent"/>.</param>
    /// <returns>Whether the event's window is this window.</returns>
    bool OwnsEvent(Handle window, Handle evt);

    /// <summary>Reads a Cocoa event's <c>NSEventType</c>.</summary>
    /// <param name="evt">The Cocoa event, from <see cref="IAppKitApplication.NextEvent"/>.</param>
    /// <returns>The event type.</returns>
    int EventType(Handle evt);

    /// <summary>Reads a Cocoa mouse event's location in window points, origin at the bottom left.</summary>
    /// <param name="evt">The Cocoa event, from <see cref="IAppKitApplication.NextEvent"/>.</param>
    /// <returns>The location.</returns>
    WindowPoint EventLocation(Handle evt);

    /// <summary>Reads a Cocoa mouse-button event's click count; only valid for button events.</summary>
    /// <param name="evt">The Cocoa event, from <see cref="IAppKitApplication.NextEvent"/>.</param>
    /// <returns>The click count.</returns>
    int ClickCount(Handle evt);

    /// <summary>
    /// Wraps the BGRA IOSurface backing an encoder pixel buffer as a GPU render target for the duration of
    /// <paramref name="draw"/> on the window's draw context, and submits the drawing to the draw queue without waiting: a
    /// signal committed after it on that queue says when it has finished.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="buffer">The encoder pixel buffer whose IOSurface is rendered into, held for the call.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="draw">Draws into the target canvas.</param>
    void DrawToSharedSurface(Handle window, PixelBufferState buffer, int width, int height, Action<SKCanvas> draw);

    /// <summary>
    /// Reads the IOSurface CEF lent one accelerated paint callback, for <see cref="CopyToPicture"/> during that callback
    /// only; the surface stays CEF's and is never released.
    /// </summary>
    /// <param name="info">CEF's borrowed paint information.</param>
    /// <returns>The borrowed surface.</returns>
    /// <exception cref="ArgumentException">CEF supplied no surface.</exception>
    Handle BorrowFrame(CefAcceleratedPaintInfo info);

    /// <summary>
    /// Copies a borrowed IOSurface into a picture on the import side's own queue and Skia context, then waits for that copy
    /// only, because its owner may reuse the surface as soon as this call returns; the draw queue's work is not waited for.
    /// </summary>
    /// <param name="window">The window, whose device imports the surface.</param>
    /// <param name="import">The import side.</param>
    /// <param name="surface">The borrowed IOSurface <see cref="BorrowFrame"/> made, the picture's size.</param>
    /// <param name="colorType">The surface's pixel layout: BGRA or RGBA, eight bits per channel.</param>
    /// <param name="picture">The picture written.</param>
    /// <exception cref="ArgumentException"><paramref name="surface"/> is no surface <see cref="BorrowFrame"/> made.</exception>
    void CopyToPicture(Handle window, Handle import, Handle surface, SKColorType colorType, MetalPicture picture);
}
