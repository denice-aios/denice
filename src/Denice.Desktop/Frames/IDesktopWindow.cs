// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// One OS's desktop window and its GPU compositor (Cocoa and Metal, Win32 and ANGLE, X11 and EGL): what remains of a desktop
/// once the run loop, frame timing, layout and recording rules are in the core. Every call is made on the desktop's main
/// thread; <see cref="ImportBrowserFrame"/> is called from Chromium's paint callback on that thread.
/// </summary>
internal interface IDesktopWindow : IDisposable
{
    /// <summary>Gets a value indicating whether the window is still open: not closed and no close or quit requested.</summary>
    bool IsOpen { get; }

    /// <summary>Gets the window's current drawable size in pixels; empty while it has no visible area.</summary>
    SKSizeI PixelSize { get; }

    /// <summary>Gets the GPU renderer the window composes with, for the run statistics.</summary>
    string Renderer { get; }

    /// <summary>Gets a value indicating whether releasing the window's native resources reported an error, after <see cref="IDisposable.Dispose"/>.</summary>
    bool ReleaseFailed { get; }

    /// <summary>Opens the scope of one loop iteration: the macOS autorelease pool; on the other systems no scope.</summary>
    /// <returns>The scope, disposed when the iteration ends.</returns>
    IDisposable BeginIteration();

    /// <summary>Dispatches the window's pending OS events, forwarding its mouse input to the browser in scene coordinates.</summary>
    /// <param name="browser">The browser receiving page input.</param>
    void PumpEvents(IPlatformBrowser browser);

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

    /// <summary>SPIKE: copies a borrowed frame of an embedded tab into that tab's own layer.</summary>
    void ImportTabFrame(int tab, scoped in BrowserGpuBuffer buffer, int format, int width, int height, SKRect visible) => throw new NotSupportedException("The browser display is a macOS spike.");

    /// <summary>SPIKE: copies a tab's layer into the frozen layer.</summary>
    void FreezeTab(int tab) => throw new NotSupportedException("The browser display is a macOS spike.");

    /// <summary>Draws the layout at the window's current pixel size and presents it; the frame is then the one a recording captures.</summary>
    /// <param name="seconds">The frame's time on the run's frame clock, which animates the orb.</param>
    /// <param name="layout">What the frame shows and where.</param>
    void Present(double seconds, in SceneLayout layout);

    /// <summary>Shows a status, such as the recording's failure, in the window title.</summary>
    /// <param name="message">The title to show.</param>
    void ShowStatus(string message);
}
