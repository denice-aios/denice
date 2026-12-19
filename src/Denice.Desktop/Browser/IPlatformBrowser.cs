// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Browser;

/// <summary>Owns the embedded browser on the application main thread.</summary>
public interface IPlatformBrowser
{
    /// <summary>Gets a value indicating whether all browsers have closed.</summary>
    bool IsClosed { get; }

    /// <summary>Gets a value indicating whether the current main-document navigation completed loading.</summary>
    bool IsReady { get; }

    /// <summary>Gets the failure of the current main-document navigation, or null; Navigate clears it.</summary>
    string? LastLoadError { get; }

    /// <summary>Gets the orb's slot the main page last reported, in the page's points, or <see langword="null"/> before its first report.</summary>
    SKRect? OrbSlot { get; }

    /// <summary>
    /// Gets the layout's orb area the main page last reported with the slot, in the page's points, or <see langword="null"/>
    /// before its first report: where the orb may grow when a camera zooms.
    /// </summary>
    SKRect? OrbArea { get; }

    /// <summary>
    /// Starts transparent GPU rendering into the registered <see cref="IPlatformBrowserFrameSink"/>, which must finish
    /// reading each borrowed surface before returning, with the mixed audio handed to the registered
    /// <see cref="IPlatformBrowserAudioSink"/>.
    /// </summary>
    /// <param name="url">The document URL.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <remarks>
    /// When Chromium's graphics run as their own process (setting webengine.gpuProcess, read here), the graphics process
    /// announces itself and its state is reported to the status door.
    /// </remarks>
    void Start(Uri url, int width, int height);

    /// <summary>Runs pending browser work on the main thread.</summary>
    void Pump();

    /// <summary>
    /// Asks the browser for its next frame. The browser draws only the frames it is asked for: its owner's frame clock asks
    /// once per tick, so the page's animations advance in step with what the window presents.
    /// </summary>
    void BeginFrame();

    /// <summary>Changes the document without replacing the browser; resets readiness and LastLoadError.</summary>
    /// <param name="url">The document URL.</param>
    void Navigate(Uri url);

    /// <summary>Changes the browser viewport.</summary>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    void Resize(int width, int height);

    /// <summary>Begins asynchronous browser shutdown.</summary>
    void RequestClose();

    /// <summary>
    /// Releases CEF after IsClosed becomes true, once the readbacks Chromium still had in flight have finished (bounded).
    /// </summary>
    void Shutdown();

    /// <summary>Delivers a pointer movement.</summary>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="leave">Whether the pointer left the viewport.</param>
    void MouseMove(int x, int y, bool leave);

    /// <summary>Delivers a mouse button. Buttons are left=0, middle=1, right=2.</summary>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="button">The mouse button number.</param>
    /// <param name="mouseUp">Whether this releases the button.</param>
    /// <param name="clickCount">The number of clicks.</param>
    void MouseClick(int x, int y, int button, bool mouseUp, int clickCount);

    /// <summary>Delivers wheel deltas.</summary>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="deltaX">The horizontal wheel delta.</param>
    /// <param name="deltaY">The vertical wheel delta.</param>
    void MouseWheel(int x, int y, int deltaX, int deltaY);
}
