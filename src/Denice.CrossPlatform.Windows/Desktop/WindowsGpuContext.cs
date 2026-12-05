// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// Owns one hardware D3D11 device shared with ANGLE and the Skia compositor. It decides which adapter is acceptable (never a
/// software rasterizer), the order of the EGL setup and teardown, what each EGL failure means, when the presentation
/// texture is reallocated, how a window surface is swapped in or rolled back, and whether teardown failed; every DXGI,
/// Direct3D, ANGLE and Skia GPU call goes through <see cref="IGraphicsAdapters"/>, <see cref="IGpuDevice"/>,
/// <see cref="IAngle"/> and <see cref="ISkiaGpu"/>, so this logic runs against fakes on any machine.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "EGL resources must be released by the owning graphics thread, not the finalizer thread.")]
internal sealed class WindowsGpuContext : IDisposable
{
    /// <summary>The PCI vendor of Microsoft's software adapters.</summary>
    internal const uint MicrosoftVendor = 0x1414;

    /// <summary>The PCI device of the Microsoft Basic Render Driver.</summary>
    internal const uint BasicRenderDevice = 0x008C;

    private readonly IGpuDevice _device;
    private readonly IAngle _angle;
    private nint _eglDevice;
    private nint _display;
    private nint _context;
    private nint _surface;
    private nint _config;
    private nint _presentationSurface;
    private IGpuTexture? _presentation;
    private ISkiaGpu? _skia;
    private bool _disposed;

    private WindowsGpuContext(IGpuDevice device, IAngle angle)
    {
        _device = device;
        _angle = angle;
    }

    /// <summary>Gets a value indicating whether native teardown reported an error.</summary>
    internal bool CleanupFailed { get; private set; }

    /// <summary>Gets the hardware device used for texture import and encoding.</summary>
    internal IGpuDevice Device => _device;

    /// <summary>Gets the owned GPU composition shared by presentation and recording.</summary>
    internal IGpuTexture Presentation => _presentation ?? throw new InvalidOperationException("No composed presentation texture exists.");

    /// <summary>Gets the Skia backend's name.</summary>
    internal string SkiaBackend => Skia.Backend;

    private ISkiaGpu Skia => _skia ?? throw new ObjectDisposedException(nameof(WindowsGpuContext));

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // The context is current on no thread between the desktop's GPU scopes; Skia's release needs it current here.
        bool released = _display == 0 || _context == 0 || _angle.MakeCurrent(_display, _surface, _context);
        _skia?.Dispose();
        _skia = null;
        if (_display != 0)
        {
            released &= _angle.MakeCurrent(_display, 0, 0);
            if (_presentationSurface != 0)
            {
                released &= _angle.DestroySurface(_display, _presentationSurface);
            }

            if (_surface != 0)
            {
                released &= _angle.DestroySurface(_display, _surface);
            }

            if (_context != 0)
            {
                released &= _angle.DestroyContext(_display, _context);
            }

            released &= _angle.Terminate(_display);
        }

        if (_eglDevice != 0)
        {
            released &= _angle.ReleaseDevice(_eglDevice);
        }

        _presentation?.Dispose();
        _presentation = null;
        _device.Dispose();
        CleanupFailed |= !released;
        _disposed = true;
    }

    /// <summary>Creates the hardware graphics context without a software fallback.</summary>
    /// <returns>The thread-affine context owner.</returns>
    internal static WindowsGpuContext Create()
    {
        IAngle angle = Angle.Create();
        return Create(GraphicsAdapters.Create(), angle, () => SkiaGpu.Create(angle));
    }

    /// <summary>Creates the graphics context over the given adapters, ANGLE and Skia factory.</summary>
    /// <param name="adapters">The system's adapters; disposed once the device exists.</param>
    /// <param name="angle">ANGLE's entry points.</param>
    /// <param name="skia">Creates the Skia GPU context on the current GLES context.</param>
    /// <returns>The thread-affine context owner.</returns>
    internal static WindowsGpuContext Create(IGraphicsAdapters adapters, IAngle angle, Func<ISkiaGpu> skia)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        ArgumentNullException.ThrowIfNull(angle);
        ArgumentNullException.ThrowIfNull(skia);
        IGpuDevice device;
        using (adapters)
        {
            device = CreateHardwareDevice(adapters);
        }

        var result = new WindowsGpuContext(device, angle);
        try
        {
            result.Initialize(skia);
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
    /// <param name="adapters">The system's adapters.</param>
    /// <returns>The hardware device.</returns>
    /// <remarks>
    /// The default device selected Microsoft Basic Render Driver in the hosted Windows fixture run.
    /// Enumerating adapters explicitly prevents that software device from satisfying the hardware requirement.
    /// </remarks>
    internal static IGpuDevice CreateHardwareDevice(IGraphicsAdapters adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        var rejected = new List<string>();
        for (uint index = 0; adapters.TryDescribe(index, out DisplayAdapter adapter); index++)
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"{adapter.Description} (vendor=0x{adapter.VendorId:X4}; device=0x{adapter.DeviceId:X4})");
            if (IsSoftwareAdapter(adapter))
            {
                rejected.Add(name + ": software adapter");
                continue;
            }

            int created = adapters.CreateDevice(index, out IGpuDevice? device);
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
        Require(_angle.MakeCurrent(_display, _surface, _context), "make the graphics context current");
    }

    /// <summary>Releases this context from the calling thread, so the desktop's other thread can make it current next.</summary>
    internal void ReleaseCurrent()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Require(_angle.MakeCurrent(_display, 0, 0), "release the graphics context");
    }

    /// <summary>Replaces the bootstrap pbuffer with the native window's presentation surface.</summary>
    /// <param name="window">The borrowed HWND, which must outlive this context.</param>
    internal void AttachWindow(nint window)
    {
        nint replacement = _angle.CreateWindowSurface(_display, _config, window);
        Require(replacement != 0, "create the window presentation surface");
        if (!_angle.MakeCurrent(_display, replacement, _context))
        {
            _ = _angle.DestroySurface(_display, replacement);
            throw new InvalidOperationException("ANGLE could not make the window surface current.");
        }

        nint previous = _surface;
        _surface = replacement;
        CleanupFailed |= !_angle.DestroySurface(_display, previous);
        Skia.Reset();
    }

    /// <summary>Wraps the current EGL window framebuffer without a CPU image.</summary>
    /// <param name="width">The physical client width.</param>
    /// <param name="height">The physical client height.</param>
    /// <returns>The borrowed framebuffer surface wrapper.</returns>
    internal SKSurface CreateWindowTarget(int width, int height)
    {
        MakeCurrent();
        return Skia.WrapFramebuffer(width, height) ?? throw new InvalidOperationException("Skia could not create the ANGLE window framebuffer.");
    }

    /// <summary>Creates the current physical-size composition target on owned GPU storage.</summary>
    /// <param name="width">Physical client width.</param>
    /// <param name="height">Physical client height.</param>
    /// <returns>The caller-owned Skia wrapper for the composition surface.</returns>
    internal SKSurface CreatePresentationTarget(int width, int height)
    {
        MakeCurrent();
        if (_presentation is null || _presentation.Layout.Width != (uint)width || _presentation.Layout.Height != (uint)height)
        {
            ReplacePresentation(width, height);
        }

        Require(_angle.MakeCurrent(_display, _presentationSurface, _context), "select the composition surface");
        Skia.Reset();

        // ANGLE stores GL row 0 of this D3D11-texture pbuffer in D3D row 0. A top-left origin keeps the texture's rows
        // top-down, as DrawTexture's import and the encoder read them; a bottom-left origin stored the frame upside down
        // (T4 run 46381677513: window corners read blue where red was drawn).
        return Skia.WrapTextureFramebuffer(width, height) ?? throw new InvalidOperationException("Skia could not wrap the composition framebuffer.");
    }

    /// <summary>Submits GPU drawing and presents the window surface.</summary>
    internal void Present()
    {
        Skia.Flush();
        Require(_angle.SwapBuffers(_display, _surface), "present the composed GPU frame");
    }

    /// <summary>Submits GPU drawing and waits until the GPU has completed it.</summary>
    internal void FlushAndWait() => Skia.FlushAndWait();

    /// <summary>Tells Skia that GLES state was changed outside it.</summary>
    internal void ResetSkia() => Skia.Reset();

    /// <summary>Creates an offscreen surface on this context's GPU, such as the orb's particle sprite.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The caller-owned surface, disposed before this context.</returns>
    internal SKSurface CreateSurface(int width, int height)
    {
        MakeCurrent();
        return Skia.CreateSurface(width, height) ?? throw new InvalidOperationException("Skia could not allocate an offscreen GPU surface.");
    }

    /// <summary>Reads the adapter selected for this hardware D3D11 device.</summary>
    /// <returns>The adapter name and PCI vendor/device identifiers.</returns>
    internal string DescribeAdapter()
    {
        DisplayAdapter adapter = _device.Adapter;
        return string.Create(CultureInfo.InvariantCulture, $"{adapter.Description}; vendor=0x{adapter.VendorId:X4}; device=0x{adapter.DeviceId:X4}");
    }

    /// <summary>Draws an owned D3D11 image through ANGLE without a CPU pixel copy.</summary>
    /// <param name="texture">The owned source texture, protected from concurrent updates.</param>
    /// <param name="canvas">The destination GPU canvas.</param>
    /// <param name="source">The visible source rectangle.</param>
    /// <param name="destination">The logical destination rectangle.</param>
    internal void DrawTexture(IGpuTexture texture, SKCanvas canvas, SKRect source, SKRect destination)
    {
        ArgumentNullException.ThrowIfNull(texture);
        ArgumentNullException.ThrowIfNull(canvas);
        nint image = _angle.CreateTextureImage(_display, texture.NativePointer);
        Require(image != 0, "import the owned browser D3D11 texture");
        uint name = 0;
        try
        {
            name = _angle.BindImageTexture(image);
            if (name == 0 || _angle.GlError() != 0)
            {
                throw new InvalidOperationException("ANGLE could not bind the owned browser texture.");
            }

            Skia.Reset();
            GpuTextureLayout layout = texture.Layout;
            if (!Skia.DrawTexture(name, (int)layout.Width, (int)layout.Height, pixels => canvas.DrawImage(pixels, source, destination, SKSamplingOptions.Default)))
            {
                throw new InvalidOperationException("Skia could not wrap the owned browser texture.");
            }

            Skia.FlushAndWait();
        }
        finally
        {
            // Complete all GL reads before the next CEF callback may overwrite our copy.
            _angle.Finish();
            if (name != 0)
            {
                _angle.DeleteTexture(name);
            }

            CleanupFailed |= !_angle.DestroyImage(_display, image);
            Skia.Reset();
        }
    }

    private void Require(bool succeeded, string operation)
    {
        if (!succeeded)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"ANGLE could not {operation}; EGL error 0x{_angle.GetError():X4}."));
        }
    }

    private void ReplacePresentation(int width, int height)
    {
        IGpuTexture replacement = _device.CreateTexture((uint)width, (uint)height, GpuFormat.Rgba8, GpuTextureUse.RenderTarget | GpuTextureUse.ShaderResource);
        nint surface = _angle.CreateTextureSurface(_display, _config, replacement.NativePointer);
        if (surface == 0)
        {
            replacement.Dispose();
            throw new InvalidOperationException("ANGLE could not create the owned D3D11 composition surface.");
        }

        if (_presentationSurface != 0)
        {
            CleanupFailed |= !_angle.DestroySurface(_display, _presentationSurface);
        }

        _presentation?.Dispose();
        _presentation = replacement;
        _presentationSurface = surface;
    }

    private void Initialize(Func<ISkiaGpu> skia)
    {
        // Media Foundation shares this device with the compositor, so its immediate context is multithread protected.
        _device.ProtectMultithreaded();

        // EGL_D3D11_DEVICE_ANGLE and EGL_PLATFORM_DEVICE_EXT bind ANGLE to our device,
        // rather than allowing a second device or software renderer to be selected.
        _eglDevice = _angle.CreateDevice(_device.NativePointer);
        Require(_eglDevice != 0, "import the D3D11 device");
        _display = _angle.GetPlatformDisplay(_eglDevice);
        Require(_display != 0, "create the device display");
        Require(_angle.Initialize(_display), "initialize the device display");
        Require(_angle.BindGlesApi(), "select OpenGL ES");

        // The compositor uses RGBA textures on the GPU.
        // A one-pixel pbuffer makes the context current before a window exists.
        Require(_angle.ChooseConfig(_display, out _config, out int count), "choose an RGBA8 GLES3 configuration");
        Require(count != 0, "find an RGBA8 GLES3 configuration");
        _context = _angle.CreateContext(_display, _config);
        Require(_context != 0, "create the GLES3 context");
        _surface = _angle.CreatePbuffer(_display, _config);
        Require(_surface != 0, "create the context surface");
        MakeCurrent();
        _skia = skia();
    }
}
