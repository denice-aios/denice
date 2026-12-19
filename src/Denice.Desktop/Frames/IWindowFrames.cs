// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Browser;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.Desktop.Frames;

/// <summary>
/// The frame side of the OS's one desktop window (<see cref="IDesktopWindow"/>), which the core's frames
/// (<see cref="DesktopFrames"/>) call: the main thread imports Chromium's frames into the layers' pictures on the import
/// context, and the frames thread draws, presents, signals and makes surfaces on the draw context, bound to it from
/// <see cref="BeginDrawing"/> to <see cref="EndDrawing"/>. Each OS registers its window once in its PlatformServices.Register
/// and maps this and <see cref="IDesktopWindow"/> to it. No member is called under the core's lock.
/// </summary>
public interface IWindowFrames
{
    /// <summary>
    /// Gets the frames the GPU has finished, read from the draw context's signal without waiting, on any thread: frame n has
    /// finished when this is above n. Zero before the first signal.
    /// </summary>
    long CompletedFrames { get; }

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
    /// <param name="frame">The callback-borrowed GPU buffer.</param>
    /// <param name="format">The Chromium color type.</param>
    /// <param name="width">The frame's pixel width.</param>
    /// <param name="height">The frame's pixel height.</param>
    /// <exception cref="BrowserFrameException">The frame cannot be imported.</exception>
    void ImportBrowserFrame(BrowserLayer layer, int picture, Handle frame, CefColorType format, int width, int height);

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
