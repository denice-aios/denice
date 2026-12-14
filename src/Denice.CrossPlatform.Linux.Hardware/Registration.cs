// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Linux.Native.Hardware.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Linux.Native.Hardware;

/// <summary>
/// Registers the Linux hardware owners: the EGL/GLES/Skia GPU, the packaged GStreamer runtime and the CUDA driver. The
/// Linux platform services call it.
/// </summary>
public static class Registration
{
    /// <summary>
    /// Registers this assembly's services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IEglGraphics>(_ => new EglGraphics());
        r.Shared<IGstMedia>(_ => new GstMedia());
        r.Shared<ICudaDriver>(_ => new CudaDriver());
    }
}
