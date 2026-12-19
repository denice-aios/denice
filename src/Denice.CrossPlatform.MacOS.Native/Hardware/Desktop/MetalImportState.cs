// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;
using SkiaSharp;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;

/// <summary>
/// A window's import side, as plain state: a second Metal command queue on the window's device and the Skia GPU context
/// on that queue. The thread that copies pictures in uses it alone, so waiting for its work never waits for the window's
/// draw queue. <see cref="IMetalWindow.OpenImport"/> opens it and <see cref="IMetalWindow.CloseImport"/> closes it.
/// </summary>
internal sealed class MetalImportState
{
    /// <summary>Initializes a new instance of the <see cref="MetalImportState"/> class.</summary>
    /// <param name="queue">The retained import command queue.</param>
    /// <param name="context">The Skia GPU context on the import queue.</param>
    internal MetalImportState(RetainedObject queue, GRContext context)
    {
        Queue = queue;
        Context = context;
    }

    /// <summary>Gets the retained import command queue.</summary>
    internal RetainedObject Queue { get; }

    /// <summary>Gets the Skia GPU context on the import queue.</summary>
    internal GRContext Context { get; }

    /// <summary>Gets or sets a value indicating whether the import side has been closed.</summary>
    internal bool IsClosed { get; set; }
}
