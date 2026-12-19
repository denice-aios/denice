// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>
/// The import side of the Linux GPU: a second GLES3 context in the window context's share group, current on the desktop's
/// main thread (with no surface, or on a 1x1 pbuffer where the display lacks EGL_KHR_surfaceless_context), and the Skia GL
/// context of its own that copies browser frames into pictures there. It is plain state, not a service: the registered
/// <see cref="IEglGraphics"/> creates it (<see cref="IEglGraphics.CreateImportContext"/>, which hands it out as an <see cref="EglImport"/>) and makes each native step on it.
/// </summary>
internal sealed class EglImportState
{
    /// <summary>Initializes a new instance of the <see cref="EglImportState"/> class for a context EGL created.</summary>
    /// <param name="context">The EGL context, zero when EGL created none.</param>
    internal EglImportState(nint context)
    {
        Context = context;
    }

    /// <summary>Gets or sets the EGL context, zero when EGL created none or once destroyed.</summary>
    internal nint Context { get; set; }

    /// <summary>Gets or sets the context's 1x1 pbuffer, zero when it is current with no surface.</summary>
    internal nint Surface { get; set; }

    /// <summary>Gets or sets the Skia GL interface on the import context.</summary>
    internal GRGlInterface? Gl { get; set; }

    /// <summary>Gets or sets the Skia GPU context on the import context.</summary>
    internal GRContext? Skia { get; set; }
}
