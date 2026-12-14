// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Windows.Native.Hardware;

/// <summary>
/// Registers the Windows hardware adapters this assembly holds: DXGI adapter enumeration, the Direct3D 11 device with its
/// textures, completion queries and shared fences, ANGLE, the Skia GPU context, the video processor, and the Media
/// Foundation sink writer and source reader. Each is the stateless behaviour half of its resource; the resources themselves
/// are plain state its callers hold. Windows's <c>PlatformServices.Register</c> calls it.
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
        r.Shared<IGraphicsAdapters>(_ => new GraphicsAdapters());
        r.Shared<IGpuDevice>(_ => new GpuDevice());
        r.Shared<IGpuTexture>(_ => new GpuTexture());
        r.Shared<IGpuFence>(_ => new GpuFence());
        r.Shared<IGpuSharedFence>(_ => new GpuSharedFence());
        r.Shared<IAngle>(_ => new Angle());
        r.Shared<ISkiaGpu>(_ => new SkiaGpu());
        r.Shared<IVideoProcessor>(_ => new VideoProcessor());
        r.Shared<ISinkWriter>(_ => new SinkWriter());
        r.Shared<IMediaReader>(_ => new MediaReader());
    }
}
