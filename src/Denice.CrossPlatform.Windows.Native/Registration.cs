// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// Registers the Windows native owners this assembly holds: the COM runtime (with the COM shapes made over it), the wave-out replacements, the Win32 window,
/// the loaded-module patcher, the kernel file calls, the Authenticode check, the system-information reads and the exit
/// signal of a watched process (its handle); the tasks over them: the thread's COM apartment, the mixer's output on the default render
/// endpoint (with DENICE's own enumerator of the system's endpoints), and libcef.dll's audio import redirection (with its
/// probe, which does nothing in production); and its hardware adapters: DXGI adapter enumeration, the Direct3D 11 device with its
/// textures, completion queries and shared fences (with the closing of the NT handles they share), ANGLE, the Skia GPU context, the video processor, and the Media
/// Foundation sink writer (with the keeper that disposes its sample callbacks once native code lets go of them) and source
/// reader. Each hardware adapter is the stateless behaviour half of its resource; the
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
        r.Shared<IComShapes>(_ => new ComShapes());
        r.Shared<IWaveOutHooks>(_ => new WaveOutHooks());
        r.Shared<IWin32Window>(_ => new Win32Window());
        r.Shared<IImagePatcher>(_ => new WindowsImagePatcher());
        r.Shared<IKernelFiles>(_ => new KernelFiles());
        r.Shared<IAuthenticode>(_ => new Authenticode());
        r.Shared<ISystemInformation>(_ => new SystemInformation());
        r.Shared<IProcessExits>(_ => new WindowsProcessExits());
        r.Shared<IComApartment>(_ => new ComApartment());
        r.Shared<IRenderEndpoint>(_ => new RenderEndpoint());
        r.Shared<ICefAudioImports>(_ => new CefAudioImports());
        r.Shared<ICefImportsProbe>(_ => new NoCefImportsProbe());
        r.Shared<IGraphicsAdapters>(_ => new GraphicsAdapters());
        r.Shared<IGpuDevice>(_ => new GpuDevice());
        r.Shared<IGpuTexture>(_ => new GpuTexture());
        r.Shared<IGpuFence>(_ => new GpuFence());
        r.Shared<IGpuSharedFence>(_ => new GpuSharedFence());
        r.Shared<ISharedHandle>(_ => new SharedHandle());
        r.Shared<IAngle>(_ => new Angle());
        r.Shared<ISkiaGpu>(_ => new SkiaGpu());
        r.Shared<IVideoProcessor>(_ => new VideoProcessor());
        r.Shared<ISinkWriter>(_ => new SinkWriter());
        r.Shared<NativeReleaseKeeper>(_ => new NativeReleaseKeeper());
        r.Shared<IMediaReader>(_ => new MediaReader());
        r.Shared<DeviceEnumeratorMaker>(_ => RenderEndpoint.CreateSystemEnumerator);
    }
}
