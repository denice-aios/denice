// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;
using SkiaSharp;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

/// <summary>
/// One open GPU window's native objects, as plain state: the Metal device and command queue, the Skia GPU context on that
/// device, the AppKit window and its <c>CAMetalLayer</c>, and the layer's current drawable size. <see cref="IMetalWindow"/>
/// opens it and does every native step on it; the desktop window that owns it keeps it and passes it back on each call.
/// </summary>
internal sealed class MetalWindowState
{
    /// <summary>Initializes a new instance of the <see cref="MetalWindowState"/> class.</summary>
    /// <param name="device">The retained Metal device.</param>
    /// <param name="queue">The retained command queue.</param>
    /// <param name="context">The Skia GPU context on the device.</param>
    /// <param name="window">The retained AppKit window, released on the main thread.</param>
    /// <param name="layer">The retained <c>CAMetalLayer</c>, released on the main thread.</param>
    internal MetalWindowState(RetainedObject device, RetainedObject queue, GRContext context, RetainedObject window, RetainedObject layer)
    {
        Device = device;
        Queue = queue;
        Context = context;
        Window = window;
        Layer = layer;
    }

    /// <summary>Gets the retained Metal device.</summary>
    internal RetainedObject Device { get; }

    /// <summary>Gets the retained command queue.</summary>
    internal RetainedObject Queue { get; }

    /// <summary>Gets the Skia GPU context on the device.</summary>
    internal GRContext Context { get; }

    /// <summary>Gets the retained AppKit window.</summary>
    internal RetainedObject Window { get; }

    /// <summary>Gets the retained <c>CAMetalLayer</c>.</summary>
    internal RetainedObject Layer { get; }

    /// <summary>Gets or sets the layer's drawable size, set only when it changes.</summary>
    internal CocoaSize DrawableSize { get; set; }

    /// <summary>Gets or sets a value indicating whether the window has been closed.</summary>
    internal bool IsClosed { get; set; }

    /// <summary>Gets or sets the latest present's command buffer, retained, for the stall trace (diagnostic).</summary>
    internal nint LastPresent { get; set; }

    /// <summary>Gets or sets when the latest present's command buffer was committed, in media time (diagnostic).</summary>
    internal double LastPresentCommitted { get; set; }

    /// <summary>Gets or sets an empty command buffer committed just before the latest frame's drawing, retained (diagnostic).</summary>
    internal nint LastBeforeDraw { get; set; }

    /// <summary>Gets or sets an empty command buffer committed just after the latest frame's drawing was flushed, retained (diagnostic).</summary>
    internal nint LastAfterDraw { get; set; }

    /// <summary>Gets or sets the GPU probe's own command queue, created on the first probe (diagnostic).</summary>
    internal nint ProbeQueue { get; set; }

    /// <summary>Gets or sets the GPU probe's 4 KB buffer (diagnostic).</summary>
    internal nint ProbeBuffer { get; set; }

    /// <summary>Gets or sets the GPU probe in flight, retained; zero when none (diagnostic).</summary>
    internal nint Probe { get; set; }

    /// <summary>Gets or sets when the GPU probe in flight was committed, in media time (diagnostic).</summary>
    internal double ProbeCommitted { get; set; }
}
