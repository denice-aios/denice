// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// Registers the Windows native owners this assembly holds: the COM runtime, the wave-out replacements, the Win32 window
/// and the loaded-module patcher; the calling thread's COM apartment (a task over the COM runtime); and its hardware
/// adapters: DXGI adapter enumeration, the Direct3D 11 device with its
/// textures, completion queries and shared fences, ANGLE, the Skia GPU context, the video processor, and the Media
/// Foundation sink writer and source reader. Each hardware adapter is the stateless behaviour half of its resource; the
/// resources themselves are plain state its callers hold. Windows's <c>PlatformServices.Register</c> calls it.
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
        r.Shared<IComRuntime>(_ => new ComRuntime());
        r.Shared<IWaveOutHooks>(_ => new WaveOutHooks());
        r.Shared<IWin32Window>(_ => new Win32Window());
        r.Shared<IImagePatcher>(_ => new WindowsImagePatcher());
        r.Shared<IComApartment>(_ => new ComApartment());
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
