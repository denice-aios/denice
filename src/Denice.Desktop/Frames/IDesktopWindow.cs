// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.Desktop.Browser;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// One OS's desktop window and its GPU compositor (Cocoa and Metal, Win32 and ANGLE, X11 and EGL): what remains of a desktop
/// once the run loop, frame timing, layout and recording rules are in the core. The window, its events, its size and its
/// title belong to the desktop's main thread; <see cref="ImportBrowserFrame"/> is called from Chromium's paint callback on
/// that thread. Its GPU work is drawn from two threads, one at a time and each inside <see cref="UseGpu"/>: imports on the
/// main thread, and <see cref="Present"/> with the recording's capture on the frames thread (<see cref="FrameThread"/>), so
/// the window keeps drawing while the main thread is busy, such as while the browser starts. Each OS registers its one
/// window as a shared service in its PlatformServices.Register; the run opens it (<see cref="Open"/>), gets it at each
/// point of use, and closes it (<see cref="Close"/>) once the browser has closed, after which it may open it again.
/// Disposing it (the lookup does at shutdown) closes it if it is open.
/// </summary>
internal interface IDesktopWindow : IDisposable
{
    /// <summary>Gets the timing of the latest GPU copy's steps, for the stall trace (diagnostic); null where not timed.</summary>
    string? LastCopyTiming => null;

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
    /// Takes the latest completed GPU probe: how long ago it was committed and how long the GPU took to finish a trivial
    /// blit, in milliseconds; null where not probed or none completed since the last take (diagnostic).
    /// </summary>
    /// <param name="ago">How long ago the probe was committed.</param>
    /// <param name="took">How long the GPU took to finish it.</param>
    /// <returns>Whether a probe completed since the last take.</returns>
    bool TryTakeGpuProbe(out TimeSpan ago, out TimeSpan took)
    {
        ago = took = TimeSpan.Zero;
        return false;
    }

    /// <summary>
    /// Opens the run's window and its GPU compositor; on an OS whose graphics cannot run the browser's renderer it throws
    /// with the reason, before any window or CEF exists.
    /// </summary>
    /// <param name="width">The scene's logical width, the window's initial size.</param>
    /// <param name="height">The scene's logical height, the window's initial size.</param>
    /// <param name="graphics">The run's graphics failures, which the window's own native callbacks record into.</param>
    /// <param name="browserGpuCopyTimeout">How long a borrowed browser GPU copy may stay pending (setting browser.gpuCopyTimeoutSeconds).</param>
    void Open(int width, int height, CallbackFailures graphics, TimeSpan browserGpuCopyTimeout);

    /// <summary>
    /// Releases the window's native resources; <see cref="ReleaseFailed"/> then tells whether that reported an error.
    /// Called once the browser has closed. Closing a closed window does nothing.
    /// </summary>
    void Close();

    /// <summary>Opens the scope of one loop iteration: the macOS autorelease pool; on the other systems no scope.</summary>
    /// <returns>The scope, disposed when the iteration ends.</returns>
    IDisposable BeginIteration();

    /// <summary>
    /// Binds the window's GPU to the calling thread until the scope is disposed, which releases it so another thread can
    /// take it next: the GL context made current and released again (Windows and Linux), or the scope's autorelease pool
    /// (macOS, whose Metal context is not bound to a thread). The caller serializes the scopes.
    /// </summary>
    /// <returns>The scope.</returns>
    IDisposable UseGpu();

    /// <summary>
    /// Dispatches the window's pending OS events, forwarding its mouse input to the registered browser
    /// (<see cref="IPlatformBrowser"/>) in scene coordinates (points).
    /// </summary>
    void PumpEvents();

    /// <summary>Creates an offscreen premultiplied surface on the window's GPU context, such as the orb's particle sprite.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The surface, owned by the caller and disposed before the window.</returns>
    SKSurface CreateSurface(int width, int height);

    /// <summary>Copies a borrowed Chromium GPU frame into the layer before returning; Chromium may reuse the buffer after.</summary>
    /// <param name="layer">The layer the frame belongs to.</param>
    /// <param name="buffer">The callback-borrowed GPU buffer.</param>
    /// <param name="format">The Chromium color type.</param>
    /// <param name="width">The frame's pixel width.</param>
    /// <param name="height">The frame's pixel height.</param>
    /// <exception cref="BrowserFrameException">The frame cannot be imported.</exception>
    void ImportBrowserFrame(BrowserLayer layer, scoped in BrowserGpuBuffer buffer, int format, int width, int height);

    /// <summary>
    /// Draws the layout at the drawable size it carries and presents it, on the frames thread inside <see cref="UseGpu"/>;
    /// the frame is then the one a recording captures. It asks nothing of the window's OS objects but its GPU.
    /// </summary>
    /// <param name="seconds">The frame's time on the run's frame clock, which animates the orb.</param>
    /// <param name="layout">What the frame shows and where.</param>
    void Present(double seconds, in SceneLayout layout);

    /// <summary>Shows a status, such as the recording's failure, in the window title.</summary>
    /// <param name="message">The title to show.</param>
    void ShowStatus(string message);
}
