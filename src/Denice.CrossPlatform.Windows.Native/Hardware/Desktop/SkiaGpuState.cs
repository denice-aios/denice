// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The Skia GLES interface and GPU context on ANGLE (the plain half of <see cref="ISkiaGpu"/>). Its holder keeps it in a
/// field and releases it through <see cref="ISkiaGpu.Release"/>; only this assembly reads the Skia GPU objects.
/// </summary>
internal sealed class SkiaGpuState
{
    /// <summary>Initializes a new instance of the <see cref="SkiaGpuState"/> class.</summary>
    /// <param name="gl">The owned GLES interface.</param>
    /// <param name="context">The owned GPU context.</param>
    internal SkiaGpuState(GRGlInterface gl, GRContext context)
    {
        Gl = gl;
        Context = context;
    }

    /// <summary>Gets the owned GLES interface.</summary>
    internal GRGlInterface Gl { get; }

    /// <summary>Gets the owned GPU context.</summary>
    internal GRContext Context { get; }
}
