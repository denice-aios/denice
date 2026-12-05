// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.Desktop.Browser;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// One OS's desktop window and its GPU compositor (Cocoa and Metal, Win32 and Direct3D 11 with ANGLE, X11 and EGL): what
/// remains of a desktop once the run loop, frame timing, layout, picture ownership and recording rules are in the core.
/// The window, its events, its size and its title belong to the desktop's main thread. Each thread owns its own GPU
/// context (frame-ownership design, approved by Tim on 2026-12-05): the main thread imports Chromium's frames on the import
/// context (its own Metal queue, Direct3D 11 device or shared EGL context), bound to it when the window opens; the frames
/// thread (<see cref="FrameThread"/>) draws, presents and copies the recording on the draw context, bound to it from
/// <see cref="BeginDrawing"/> to <see cref="EndDrawing"/>. Neither context is passed between threads. Each browser layer
/// has <see cref="LayerPictures.Count"/> pictures, which the core hands between the threads; the window keeps their GPU
/// storage, made and freed by the main thread. The draw context signals each frame's number after its GPU work
/// (<see cref="SignalFrame"/>), and <see cref="CompletedFrames"/> reads that signal without waiting, so the core knows when
/// a replaced picture is free again and whether the screen is behind. No member is called under the core's lock. Each OS
/// registers its one window as a shared service in its PlatformServices.Register; the run opens it (<see cref="Open"/>),
/// gets it at each point of use, and closes it (<see cref="Close"/>) once the browser has closed, after which it may open
/// it again. Disposing it (the lookup does at shutdown) closes it if it is open.
/// </summary>
internal interface IDesktopWindow : IDisposable
{
    /// <summary>Gets a value indicating whether the window is still open: not closed and no close or quit requested.</summary>
    bool IsOpen { get; }

    /// <summary>Gets the window's current drawable size in pixels; empty while it has no visible area.</summary>
    SKSizeI PixelSize { get; }

    /// <summary>
    /// Gets the window's current content size in points (device-independent): the page's viewport and the scene, one CSS
    /// pixel to one point; empty while it has no visible area.
    /// </summary>
    SKSizeI PointSize { get; }

    /// <summary>Gets the GPU renderer the window composes with, for the run statistics.</summary>
    string Renderer { get; }

    /// <summary>Gets a value indicating whether releasing the window's native resources reported an error, after <see cref="Close"/>.</summary>
    bool ReleaseFailed { get; }

    /// <summary>
    /// Gets the frames the GPU has finished, read from the draw context's signal without waiting, on any thread: frame n has
    /// finished when this is above n. Zero before the first signal.
    /// </summary>
    long CompletedFrames { get; }

    /// <summary>
    /// Opens the run's window and its GPU compositor, with the import context bound to the calling thread, the main thread,
    /// for as long as the window is open; on an OS whose graphics cannot run the browser's renderer it throws with the
    /// reason, before any window or CEF exists.
    /// </summary>
    /// <param name="width">The scene's logical width, the window's initial size.</param>
    /// <param name="height">The scene's logical height, the window's initial size.</param>
    /// <param name="graphics">The run's graphics failures, which the window's own native callbacks record into.</param>
    /// <param name="browserGpuCopyTimeout">How long a borrowed browser GPU copy may stay pending (setting browser.gpuCopyTimeoutSeconds).</param>
    void Open(int width, int height, CallbackFailures graphics, TimeSpan browserGpuCopyTimeout);

    /// <summary>
    /// Releases the window's native resources, the pictures included; <see cref="ReleaseFailed"/> then tells whether that
    /// reported an error. Called on the main thread once the browser has closed and the frames thread has ended drawing.
    /// Closing a closed window does nothing.
    /// </summary>
    void Close();

    /// <summary>Opens the scope of one loop iteration: the macOS autorelease pool; on the other systems no scope.</summary>
    /// <returns>The scope, disposed when the iteration ends.</returns>
    IDisposable BeginIteration();

    /// <summary>
    /// Dispatches the window's pending OS events, forwarding its mouse input to the registered browser
    /// (<see cref="IPlatformBrowser"/>) in scene coordinates (points), mapped as the fit says.
    /// </summary>
    /// <param name="fit">How the scene sits in the window: its own content, or a fixed scene shown fitted.</param>
    void PumpEvents(SceneFit fit);

    /// <summary>
    /// Binds the draw context to the calling thread, the frames thread, until <see cref="EndDrawing"/>; every draw, present,
    /// recording copy and signal runs there.
    /// </summary>
    void BeginDrawing();

    /// <summary>
    /// Waits for the draw context's submitted work and releases it from the frames thread, so the main thread can close the
    /// window. Ending when not drawing does nothing.
    /// </summary>
    void EndDrawing();

    /// <summary>Creates an offscreen premultiplied surface on the draw context, such as the orb's particle sprite.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The surface, owned by the caller on the frames thread and disposed before <see cref="EndDrawing"/>.</returns>
    SKSurface CreateSurface(int width, int height);

    /// <summary>
    /// Copies a borrowed Chromium GPU frame into one of the layer's pictures on the import context, making or remaking the
    /// picture at the frame's size, and waits for that copy only before returning: Chromium may reuse the buffer after.
    /// The core gives the main thread the picture; no other thread uses it meanwhile.
    /// </summary>
    /// <param name="layer">The layer the frame belongs to.</param>
    /// <param name="picture">The layer's picture written, 0 to <see cref="LayerPictures.Count"/> - 1.</param>
    /// <param name="buffer">The callback-borrowed GPU buffer.</param>
    /// <param name="format">The Chromium color type.</param>
    /// <param name="width">The frame's pixel width.</param>
    /// <param name="height">The frame's pixel height.</param>
    /// <exception cref="BrowserFrameException">The frame cannot be imported.</exception>
    void ImportBrowserFrame(BrowserLayer layer, int picture, scoped in BrowserGpuBuffer buffer, int format, int width, int height);

    /// <summary>
    /// Draws the layout at the drawable size it carries, with the pictures it names, on the draw context, and presents it to
    /// the screen unless <paramref name="toScreen"/> is <see langword="false"/>; the drawn frame is then the one a recording
    /// copies. It submits the GPU work and does not wait for it. It asks nothing of the window's OS objects but its GPU.
    /// </summary>
    /// <param name="seconds">The frame's time on the run's frame clock, which animates the orb.</param>
    /// <param name="layout">What the frame shows and where.</param>
    /// <param name="toScreen">Whether the frame is presented on screen; while the GPU is behind the core skips the screen.</param>
    void Present(double seconds, in SceneLayout layout, bool toScreen);

    /// <summary>
    /// Signals, on the draw context after every GPU step submitted for the frame (its drawing, present and recording copy),
    /// that the frame is finished once the GPU gets there; it does not wait.
    /// </summary>
    /// <param name="frame">The frame's slot on the run's frame clock; each signal's frame is above the last.</param>
    void SignalFrame(long frame);

    /// <summary>Shows a status, such as the recording's failure, in the window title.</summary>
    /// <param name="message">The title to show.</param>
    void ShowStatus(string message);
}
