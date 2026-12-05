// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// Owns one hardware D3D11 device shared with ANGLE and the Skia compositor. It decides which adapter is acceptable (never a
/// software rasterizer), the order of the EGL setup and teardown, what each EGL failure means, when the presentation
/// texture is reallocated, how a window surface is swapped in or rolled back, and whether teardown failed; every DXGI,
/// Direct3D, ANGLE and Skia GPU call goes through <see cref="IGraphicsAdapters"/>, <see cref="IGpuDevice"/>,
/// <see cref="IGpuTexture"/>, <see cref="IAngle"/> and <see cref="ISkiaGpu"/>, fetched from the lookup where it is used,
/// so this logic runs against fakes on any machine. It holds only the plain state of its device, presentation texture and
/// Skia context.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "EGL resources must be released by the owning graphics thread, not the finalizer thread.")]
internal sealed class WindowsGpuContext : IDisposable
{
    /// <summary>The PCI vendor of Microsoft's software adapters.</summary>
    internal const uint MicrosoftVendor = 0x1414;

    /// <summary>The PCI device of the Microsoft Basic Render Driver.</summary>
    internal const uint BasicRenderDevice = 0x008C;

    private readonly GpuDeviceState _device;
    private nint _eglDevice;
    private nint _display;
    private nint _context;
    private nint _surface;
    private nint _config;
    private nint _presentationSurface;
    private GpuTextureState? _presentation;
    private SkiaGpuState? _skia;
    private bool _disposed;

    private WindowsGpuContext(GpuDeviceState device)
    {
        _device = device;
    }

    /// <summary>Gets a value indicating whether native teardown reported an error.</summary>
    internal bool CleanupFailed { get; private set; }

    /// <summary>Gets the hardware device used for texture import and encoding.</summary>
    internal GpuDeviceState Device => _device;

    /// <summary>Gets the owned GPU composition shared by presentation and recording.</summary>
    internal GpuTextureState Presentation => _presentation ?? throw new InvalidOperationException("No composed presentation texture exists.");

    /// <summary>Gets the Skia backend's name.</summary>
    internal string SkiaBackend => ServiceLookup.Get<ISkiaGpu>().Backend(Skia);

    private SkiaGpuState Skia => _skia ?? throw new ObjectDisposedException(nameof(WindowsGpuContext));

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // The context is current on no thread between the desktop's GPU scopes; Skia's release needs it current here.
        IAngle angle = ServiceLookup.Get<IAngle>();
        bool released = _display == 0 || _context == 0 || angle.MakeCurrent(_display, _surface, _context);
        if (_skia is not null)
        {
            ServiceLookup.Get<ISkiaGpu>().Release(_skia);
            _skia = null;
        }

        if (_display != 0)
        {
            released &= angle.MakeCurrent(_display, 0, 0);
            if (_presentationSurface != 0)
            {
                released &= angle.DestroySurface(_display, _presentationSurface);
            }

            if (_surface != 0)
            {
                released &= angle.DestroySurface(_display, _surface);
            }

            if (_context != 0)
            {
                released &= angle.DestroyContext(_display, _context);
            }

            released &= angle.Terminate(_display);
        }

        if (_eglDevice != 0)
        {
            released &= angle.ReleaseDevice(_eglDevice);
        }

        if (_presentation is not null)
        {
            ServiceLookup.Get<IGpuTexture>().Release(_presentation);
            _presentation = null;
        }

        ServiceLookup.Get<IGpuDevice>().Release(_device);
        CleanupFailed |= !released;
        _disposed = true;
    }

    /// <summary>Creates the hardware graphics context without a software fallback.</summary>
    /// <returns>The thread-affine context owner.</returns>
    internal static WindowsGpuContext Create()
    {
        IGraphicsAdapters adapters = ServiceLookup.Get<IGraphicsAdapters>();
        GraphicsAdaptersState enumeration = adapters.Open();
        GpuDeviceState device;
        try
        {
            device = CreateHardwareDevice(enumeration);
        }
        finally
        {
            adapters.Close(enumeration);
        }

        var result = new WindowsGpuContext(device);
        try
        {
            result.Initialize();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>Gets a value indicating whether an adapter is a software rasterizer, which never satisfies the hardware requirement.</summary>
    /// <param name="adapter">The adapter.</param>
    /// <returns>Whether DXGI flags it as software or it is the Microsoft Basic Render Driver.</returns>
    internal static bool IsSoftwareAdapter(DisplayAdapter adapter) =>
        adapter.IsSoftware || (adapter.VendorId == MicrosoftVendor && adapter.DeviceId == BasicRenderDevice);

    /// <summary>Creates the device on the first DXGI adapter that is not a software rasterizer.</summary>
    /// <param name="enumeration">One enumeration of the system's adapters.</param>
    /// <returns>The hardware device.</returns>
    /// <remarks>
    /// The default device selected Microsoft Basic Render Driver in the hosted Windows fixture run.
    /// Enumerating adapters explicitly prevents that software device from satisfying the hardware requirement.
    /// </remarks>
    internal static GpuDeviceState CreateHardwareDevice(GraphicsAdaptersState enumeration)
    {
        ArgumentNullException.ThrowIfNull(enumeration);
        IGraphicsAdapters adapters = ServiceLookup.Get<IGraphicsAdapters>();
        var rejected = new List<string>();
        for (uint index = 0; adapters.TryDescribe(enumeration, index, out DisplayAdapter adapter); index++)
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"{adapter.Description} (vendor=0x{adapter.VendorId:X4}; device=0x{adapter.DeviceId:X4})");
            if (IsSoftwareAdapter(adapter))
            {
                rejected.Add(name + ": software adapter");
                continue;
            }

            int created = adapters.CreateDevice(enumeration, index, out GpuDeviceState? device);
            if (device is not null)
            {
                return device;
            }

            rejected.Add(string.Create(CultureInfo.InvariantCulture, $"{name}: D3D11CreateDevice HRESULT 0x{created:X8}"));
        }

        throw new InvalidOperationException("No hardware D3D11 adapter with video support is available; software rendering is not substituted. Adapters: " + (rejected.Count == 0 ? "none" : string.Join("; ", rejected)) + ".");
    }

    /// <summary>Makes this context current on the calling thread, which the desktop's GPU scope gives it.</summary>
    internal void MakeCurrent()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Require(ServiceLookup.Get<IAngle>().MakeCurrent(_display, _surface, _context), "make the graphics context current");
    }

    /// <summary>Releases this context from the calling thread, so the desktop's other thread can make it current next.</summary>
    internal void ReleaseCurrent()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Require(ServiceLookup.Get<IAngle>().MakeCurrent(_display, 0, 0), "release the graphics context");
    }

    /// <summary>Replaces the bootstrap pbuffer with the native window's presentation surface.</summary>
    /// <param name="window">The borrowed HWND, which must outlive this context.</param>
    internal void AttachWindow(nint window)
    {
        IAngle angle = ServiceLookup.Get<IAngle>();
        nint replacement = angle.CreateWindowSurface(_display, _config, window);
        Require(replacement != 0, "create the window presentation surface");
        if (!angle.MakeCurrent(_display, replacement, _context))
        {
            _ = angle.DestroySurface(_display, replacement);
            throw new InvalidOperationException("ANGLE could not make the window surface current.");
        }

        nint previous = _surface;
        _surface = replacement;
        CleanupFailed |= !angle.DestroySurface(_display, previous);
        ServiceLookup.Get<ISkiaGpu>().Reset(Skia);
    }

    /// <summary>Wraps the current EGL window framebuffer without a CPU image.</summary>
    /// <param name="width">The physical client width.</param>
    /// <param name="height">The physical client height.</param>
    /// <returns>The borrowed framebuffer surface wrapper.</returns>
    internal SKSurface CreateWindowTarget(int width, int height)
    {
        MakeCurrent();
        return ServiceLookup.Get<ISkiaGpu>().WrapFramebuffer(Skia, width, height) ?? throw new InvalidOperationException("Skia could not create the ANGLE window framebuffer.");
    }

    /// <summary>Creates the current physical-size composition target on owned GPU storage.</summary>
    /// <param name="width">Physical client width.</param>
    /// <param name="height">Physical client height.</param>
    /// <returns>The caller-owned Skia wrapper for the composition surface.</returns>
    internal SKSurface CreatePresentationTarget(int width, int height)
    {
        MakeCurrent();
        if (_presentation is null || !HasSize(_presentation, width, height))
        {
            ReplacePresentation(width, height);
        }

        Require(ServiceLookup.Get<IAngle>().MakeCurrent(_display, _presentationSurface, _context), "select the composition surface");
        ISkiaGpu skia = ServiceLookup.Get<ISkiaGpu>();
        skia.Reset(Skia);

        // ANGLE stores GL row 0 of this D3D11-texture pbuffer in D3D row 0. A top-left origin keeps the texture's rows
        // top-down, as DrawTexture's import and the encoder read them; a bottom-left origin stored the frame upside down
        // (T4 run 46381677513: window corners read blue where red was drawn).
        return skia.WrapTextureFramebuffer(Skia, width, height) ?? throw new InvalidOperationException("Skia could not wrap the composition framebuffer.");
    }

    /// <summary>Submits GPU drawing and presents the window surface.</summary>
    internal void Present()
    {
        ServiceLookup.Get<ISkiaGpu>().Flush(Skia);
        Require(ServiceLookup.Get<IAngle>().SwapBuffers(_display, _surface), "present the composed GPU frame");
    }

    /// <summary>Submits GPU drawing and waits until the GPU has completed it.</summary>
    internal void FlushAndWait() => ServiceLookup.Get<ISkiaGpu>().FlushAndWait(Skia);

    /// <summary>Tells Skia that GLES state was changed outside it.</summary>
    internal void ResetSkia() => ServiceLookup.Get<ISkiaGpu>().Reset(Skia);

    /// <summary>Creates an offscreen surface on this context's GPU, such as the orb's particle sprite.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The caller-owned surface, disposed before this context.</returns>
    internal SKSurface CreateSurface(int width, int height)
    {
        MakeCurrent();
        return ServiceLookup.Get<ISkiaGpu>().CreateSurface(Skia, width, height) ?? throw new InvalidOperationException("Skia could not allocate an offscreen GPU surface.");
    }

    /// <summary>Reads the adapter selected for this hardware D3D11 device.</summary>
    /// <returns>The adapter name and PCI vendor/device identifiers.</returns>
    internal string DescribeAdapter()
    {
        DisplayAdapter adapter = ServiceLookup.Get<IGpuDevice>().Adapter(_device);
        return string.Create(CultureInfo.InvariantCulture, $"{adapter.Description}; vendor=0x{adapter.VendorId:X4}; device=0x{adapter.DeviceId:X4}");
    }

    /// <summary>Draws an owned D3D11 image through ANGLE without a CPU pixel copy.</summary>
    /// <param name="texture">The owned source texture, protected from concurrent updates.</param>
    /// <param name="canvas">The destination GPU canvas.</param>
    /// <param name="source">The visible source rectangle.</param>
    /// <param name="destination">The logical destination rectangle.</param>
    internal void DrawTexture(GpuTextureState texture, SKCanvas canvas, SKRect source, SKRect destination)
    {
        ArgumentNullException.ThrowIfNull(texture);
        ArgumentNullException.ThrowIfNull(canvas);
        IAngle angle = ServiceLookup.Get<IAngle>();
        ISkiaGpu skia = ServiceLookup.Get<ISkiaGpu>();
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        nint image = angle.CreateTextureImage(_display, textures.NativePointer(texture));
        Require(image != 0, "import the owned browser D3D11 texture");
        uint name = 0;
        try
        {
            name = angle.BindImageTexture(image);
            if (name == 0 || angle.GlError() != 0)
            {
                throw new InvalidOperationException("ANGLE could not bind the owned browser texture.");
            }

            skia.Reset(Skia);
            GpuTextureLayout layout = textures.Layout(texture);
            if (!skia.DrawTexture(Skia, name, (int)layout.Width, (int)layout.Height, pixels => canvas.DrawImage(pixels, source, destination, SKSamplingOptions.Default)))
            {
                throw new InvalidOperationException("Skia could not wrap the owned browser texture.");
            }

            skia.FlushAndWait(Skia);
        }
        finally
        {
            // Complete all GL reads before the next CEF callback may overwrite our copy.
            angle.Finish();
            if (name != 0)
            {
                angle.DeleteTexture(name);
            }

            CleanupFailed |= !angle.DestroyImage(_display, image);
            skia.Reset(Skia);
        }
    }

    private static bool HasSize(GpuTextureState texture, int width, int height)
    {
        GpuTextureLayout layout = ServiceLookup.Get<IGpuTexture>().Layout(texture);
        return layout.Width == (uint)width && layout.Height == (uint)height;
    }

    private static void Require(bool succeeded, string operation)
    {
        if (!succeeded)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"ANGLE could not {operation}; EGL error 0x{ServiceLookup.Get<IAngle>().GetError():X4}."));
        }
    }

    private void ReplacePresentation(int width, int height)
    {
        IAngle angle = ServiceLookup.Get<IAngle>();
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        GpuTextureState replacement = ServiceLookup.Get<IGpuDevice>().CreateTexture(_device, (uint)width, (uint)height, GpuFormat.Rgba8, GpuTextureUse.RenderTarget | GpuTextureUse.ShaderResource);
        nint surface = angle.CreateTextureSurface(_display, _config, textures.NativePointer(replacement));
        if (surface == 0)
        {
            textures.Release(replacement);
            throw new InvalidOperationException("ANGLE could not create the owned D3D11 composition surface.");
        }

        if (_presentationSurface != 0)
        {
            CleanupFailed |= !angle.DestroySurface(_display, _presentationSurface);
        }

        if (_presentation is not null)
        {
            textures.Release(_presentation);
        }

        _presentation = replacement;
        _presentationSurface = surface;
    }

    private void Initialize()
    {
        IGpuDevice device = ServiceLookup.Get<IGpuDevice>();
        IAngle angle = ServiceLookup.Get<IAngle>();

        // Media Foundation shares this device with the compositor, so its immediate context is multithread protected.
        device.ProtectMultithreaded(_device);

        // EGL_D3D11_DEVICE_ANGLE and EGL_PLATFORM_DEVICE_EXT bind ANGLE to our device,
        // rather than allowing a second device or software renderer to be selected.
        _eglDevice = angle.CreateDevice(device.NativePointer(_device));
        Require(_eglDevice != 0, "import the D3D11 device");
        _display = angle.GetPlatformDisplay(_eglDevice);
        Require(_display != 0, "create the device display");
        Require(angle.Initialize(_display), "initialize the device display");
        Require(angle.BindGlesApi(), "select OpenGL ES");

        // The compositor uses RGBA textures on the GPU.
        // A one-pixel pbuffer makes the context current before a window exists.
        Require(angle.ChooseConfig(_display, out _config, out int count), "choose an RGBA8 GLES3 configuration");
        Require(count != 0, "find an RGBA8 GLES3 configuration");
        _context = angle.CreateContext(_display, _config);
        Require(_context != 0, "create the GLES3 context");
        _surface = angle.CreatePbuffer(_display, _config);
        Require(_surface != 0, "create the context surface");
        MakeCurrent();
        _skia = ServiceLookup.Get<ISkiaGpu>().Create();
    }
}
