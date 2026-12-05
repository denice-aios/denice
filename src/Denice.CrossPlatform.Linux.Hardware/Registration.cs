// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Linux.Hardware.Desktop;
using Denice.CrossPlatform.Linux.Hardware.Recording;

namespace Denice.CrossPlatform.Linux.Hardware;

/// <summary>
/// Registers the Linux hardware owners: the EGL/GLES/Skia GPU, the packaged GStreamer runtime and the CUDA driver. The
/// Linux platform services call it.
/// </summary>
internal static class Registration
{
    /// <summary>
    /// Registers this assembly's services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IEglGraphics>(_ => new EglGraphics());
        r.Shared<IGstMedia>(_ => new GstMedia());
        r.Shared<ICudaDriver>(_ => new CudaDriver());
    }
}
