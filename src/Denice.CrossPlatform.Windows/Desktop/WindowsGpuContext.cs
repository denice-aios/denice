// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// Owns the draw context: one hardware D3D11 device shared with ANGLE, the Skia compositor and the encoder, bound to one
/// thread at a time (the frames thread while the window draws), and never waited on per frame. It decides which adapter is
/// acceptable (never a software rasterizer), the order of the EGL setup and teardown, what each EGL failure means, when the
/// presentation texture is reallocated and its picture rebound, how a window surface is swapped in or rolled back, and
/// whether teardown failed; every DXGI,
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

    private readonly Handle _device;
    private Handle? _eglDevice;
    private Handle? _display;
    private Handle? _context;
    private Handle? _surface;
    private Handle? _presentationSurface;
    private Handle? _presentation;
    private GlPicture? _presentationPicture;
    private Handle? _skia;
    private bool _disposed;

    private WindowsGpuContext(Handle device)
    {
        _device = device;
    }

    /// <summary>Gets a value indicating whether native teardown reported an error.</summary>
    internal bool CleanupFailed { get; private set; }

    /// <summary>Gets the hardware device used for texture import and encoding.</summary>
    internal Handle Device => _device;

    /// <summary>Gets the owned GPU composition shared by presentation and recording.</summary>
    internal Handle Presentation => _presentation ?? throw new InvalidOperationException("No composed presentation texture exists.");

    /// <summary>Gets the Skia backend's name.</summary>
    internal string SkiaBackend => ServiceLookup.Get<ISkiaGpu>().Backend(Skia);

    private Handle Skia => _skia ?? throw new ObjectDisposedException(nameof(WindowsGpuContext));

    private Handle Display => _display ?? throw new ObjectDisposedException(nameof(WindowsGpuContext));

    // The display owns its configurations (EGL has no call that releases one), so the context keeps none: each use chooses
    // it again from the display, which answers the same attributes with the same configuration.
    private Handle Config => ChooseConfig(ServiceLookup.Get<IAngle>(), Display);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // The context is current on no thread between the desktop's GPU scopes; Skia's release needs it current here.
        IAngle angle = ServiceLookup.Get<IAngle>();
        bool released = _display is null || _context is null || angle.MakeCurrent(_display, _surface, _context);
        if (_presentationPicture is not null)
        {
            ReleasePicture(_presentationPicture);
            _presentationPicture = null;
        }

        if (_skia is not null)
        {
            ServiceLookup.Get<ISkiaGpu>().Release(_skia);
            _skia = null;
        }

        if (_display is not null)
        {
            released &= angle.MakeCurrent(_display, null, null);
            if (_presentationSurface is not null)
            {
                released &= angle.DestroySurface(_display, _presentationSurface);
            }

            if (_surface is not null)
            {
                released &= angle.DestroySurface(_display, _surface);
            }

            if (_context is not null)
            {
                released &= angle.DestroyContext(_display, _context);
            }

            released &= angle.Terminate(_display);
        }

        if (_eglDevice is not null)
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
        Handle enumeration = adapters.Open();
        Handle device;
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
    internal static Handle CreateHardwareDevice(Handle enumeration)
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

            int created = adapters.CreateDevice(enumeration, index, out Handle? device);
            if (device is not null)
            {
                return device;
            }

            rejected.Add(string.Create(CultureInfo.InvariantCulture, $"{name}: D3D11CreateDevice HRESULT 0x{created:X8}"));
        }

        throw new InvalidOperationException("No hardware D3D11 adapter with video support is available; software rendering is not substituted. Adapters: " + (rejected.Count == 0 ? "none" : string.Join("; ", rejected)) + ".");
    }

    /// <summary>
    /// Creates a second hardware device on exactly the adapter of a device, found by its locally unique identifier: the
    /// main thread's import device beside the compositor's (frame-ownership design, Decision 2B).
    /// </summary>
    /// <param name="device">The device whose adapter the new one runs on.</param>
    /// <returns>The new device, owned by the caller.</returns>
    internal static Handle CreateDeviceOnAdapterOf(Handle device)
    {
        long luid = ServiceLookup.Get<IGpuDevice>().Adapter(device).Luid;
        IGraphicsAdapters adapters = ServiceLookup.Get<IGraphicsAdapters>();
        Handle enumeration = adapters.Open();
        try
        {
            int created = adapters.CreateDeviceByLuid(enumeration, luid, out Handle? second);
            return second ?? throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"No second D3D11 device could be created on the compositor's adapter (luid=0x{luid:X16}): HRESULT 0x{created:X8}."));
        }
        finally
        {
            adapters.Close(enumeration);
        }
    }

    /// <summary>Binds this context to the calling thread: the thread that opens it, then the frames thread from the window's BeginDrawing to its EndDrawing.</summary>
    internal void MakeCurrent()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Require(ServiceLookup.Get<IAngle>().MakeCurrent(Display, _surface, _context), "make the graphics context current");
    }

    /// <summary>Releases this context from the calling thread, so another thread can bind it next.</summary>
    internal void ReleaseCurrent()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Require(ServiceLookup.Get<IAngle>().MakeCurrent(Display, null, null), "release the graphics context");
    }

    /// <summary>Replaces the bootstrap pbuffer with the native window's presentation surface.</summary>
    /// <param name="window">The desktop window (<see cref="Native.IWin32Window.Open"/>), which must outlive this context.</param>
    internal void AttachWindow(Handle window)
    {
        IAngle angle = ServiceLookup.Get<IAngle>();
        Handle replacement = angle.CreateWindowSurface(Display, Config, window) ?? throw Failed("create the window presentation surface");
        if (!angle.MakeCurrent(Display, replacement, _context))
        {
            _ = angle.DestroySurface(Display, replacement);
            throw new InvalidOperationException("ANGLE could not make the window surface current.");
        }

        Handle? previous = _surface;
        _surface = replacement;
        if (previous is not null)
        {
            CleanupFailed |= !angle.DestroySurface(Display, previous);
        }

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

        Require(ServiceLookup.Get<IAngle>().MakeCurrent(Display, _presentationSurface, _context), "select the composition surface");
        ISkiaGpu skia = ServiceLookup.Get<ISkiaGpu>();
        skia.Reset(Skia);

        // ANGLE stores GL row 0 of this D3D11-texture pbuffer in D3D row 0. A top-left origin keeps the texture's rows
        // top-down, as DrawPresentation's import and the encoder read them; a bottom-left origin stored the frame upside down
        // (T4 run 46381677513: window corners read blue where red was drawn).
        return skia.WrapTextureFramebuffer(Skia, width, height) ?? throw new InvalidOperationException("Skia could not wrap the composition framebuffer.");
    }

    /// <summary>Submits GPU drawing and presents the window surface.</summary>
    internal void Present()
    {
        ServiceLookup.Get<ISkiaGpu>().Flush(Skia);
        Require(ServiceLookup.Get<IAngle>().SwapBuffers(Display, _surface ?? throw new ObjectDisposedException(nameof(WindowsGpuContext))), "present the composed GPU frame");
    }

    /// <summary>Submits GPU drawing and waits until the GPU has completed it; only where drawing ends, never per frame.</summary>
    internal void FlushAndWait() => ServiceLookup.Get<ISkiaGpu>().FlushAndWait(Skia);

    /// <summary>
    /// Submits Skia's recorded drawing to ANGLE without waiting: ANGLE records it on the device's immediate context, so any
    /// later Direct3D step on that context (the recording's conversion, the frame's signal) runs after it.
    /// </summary>
    internal void Flush() => ServiceLookup.Get<ISkiaGpu>().Flush(Skia);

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

    /// <summary>
    /// Draws an owned D3D11 texture through ANGLE once, without a CPU pixel copy and without waiting: it is bound, drawn,
    /// submitted and unbound (<see cref="BindTexture"/>, <see cref="DrawPicture"/>, <see cref="ReleasePicture"/>).
    /// </summary>
    /// <param name="texture">The owned source texture on this context's device.</param>
    /// <param name="canvas">The destination GPU canvas.</param>
    /// <param name="source">The visible source rectangle.</param>
    /// <param name="destination">The logical destination rectangle.</param>
    internal void DrawTexture(Handle texture, SKCanvas canvas, SKRect source, SKRect destination)
    {
        GlPicture picture = BindTexture(texture);
        try
        {
            DrawPicture(picture, canvas, source, destination);

            // Skia issues the draw's GL calls at its flush; the texture must still be bound then.
            Flush();
        }
        finally
        {
            ReleasePicture(picture);
        }
    }

    /// <summary>
    /// Binds an owned D3D11 texture on this context's device as a GLES texture (an EGL image), once for as long as it is
    /// drawn; <see cref="ReleasePicture"/> unbinds it on the thread the context is current on.
    /// </summary>
    /// <param name="texture">The texture, which the caller keeps alive while the picture is bound.</param>
    /// <returns>The bound picture.</returns>
    internal GlPicture BindTexture(Handle texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        IAngle angle = ServiceLookup.Get<IAngle>();
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        Handle image = angle.CreateTextureImage(Display, textures.NativePointer(texture)) ?? throw Failed("import the owned browser D3D11 texture");
        uint name = angle.BindImageTexture(image);
        if (name == 0 || angle.GlError() != 0)
        {
            ReleasePicture(new GlPicture(image, name, 0, 0));
            throw new InvalidOperationException("ANGLE could not bind the owned browser texture.");
        }

        // The binding changed GLES state outside Skia.
        ServiceLookup.Get<ISkiaGpu>().Reset(Skia);
        GpuTextureLayout layout = textures.Layout(texture);
        return new GlPicture(image, name, (int)layout.Width, (int)layout.Height);
    }

    /// <summary>Records a bound picture's draw on a canvas of this context; Skia issues it at its next flush, which nothing here waits for.</summary>
    /// <param name="picture">The bound picture.</param>
    /// <param name="canvas">The destination GPU canvas.</param>
    /// <param name="source">The visible source rectangle.</param>
    /// <param name="destination">The logical destination rectangle.</param>
    internal void DrawPicture(GlPicture picture, SKCanvas canvas, SKRect source, SKRect destination)
    {
        ArgumentNullException.ThrowIfNull(picture);
        ArgumentNullException.ThrowIfNull(canvas);
        if (!ServiceLookup.Get<ISkiaGpu>().DrawTexture(Skia, picture.Texture, picture.Width, picture.Height, pixels => canvas.DrawImage(pixels, source, destination, SKSamplingOptions.Default)))
        {
            throw new InvalidOperationException("Skia could not wrap the owned browser texture.");
        }
    }

    /// <summary>
    /// Unbinds a picture after Skia has issued its draws: GLES keeps the texture's storage until the GPU has finished with
    /// it, so nothing waits.
    /// </summary>
    /// <param name="picture">The bound picture.</param>
    internal void ReleasePicture(GlPicture picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        IAngle angle = ServiceLookup.Get<IAngle>();
        if (picture.Texture != 0)
        {
            angle.DeleteTexture(picture.Texture);
        }

        CleanupFailed |= !angle.DestroyImage(Display, picture.Image);
        ServiceLookup.Get<ISkiaGpu>().Reset(Skia);
    }

    /// <summary>
    /// Draws the whole composed presentation texture onto a canvas at a destination, through its picture bound once per
    /// presentation texture, without waiting.
    /// </summary>
    /// <param name="canvas">The destination GPU canvas, such as the window framebuffer.</param>
    /// <param name="destination">Where the composition lands on the canvas, fitted into the window.</param>
    internal void DrawPresentation(SKCanvas canvas, SKRect destination)
    {
        GlPicture picture = _presentationPicture ??= BindTexture(Presentation);
        DrawPicture(picture, canvas, SKRect.Create(picture.Width, picture.Height), destination);
    }

    private static bool HasSize(Handle texture, int width, int height)
    {
        GpuTextureLayout layout = ServiceLookup.Get<IGpuTexture>().Layout(texture);
        return layout.Width == (uint)width && layout.Height == (uint)height;
    }

    // One RGBA8, GLES3-renderable pbuffer and window configuration of the display.
    private static Handle ChooseConfig(IAngle angle, Handle display)
    {
        Require(angle.ChooseConfig(display, out Handle? config, out int count), "choose an RGBA8 GLES3 configuration");
        return count != 0 && config is not null ? config : throw Failed("find an RGBA8 GLES3 configuration");
    }

    private static void Require(bool succeeded, string operation)
    {
        if (!succeeded)
        {
            throw Failed(operation);
        }
    }

    private static InvalidOperationException Failed(string operation) =>
        new(string.Create(CultureInfo.InvariantCulture, $"ANGLE could not {operation}; EGL error 0x{ServiceLookup.Get<IAngle>().GetError():X4}."));

    private void ReplacePresentation(int width, int height)
    {
        IAngle angle = ServiceLookup.Get<IAngle>();
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        Handle replacement = ServiceLookup.Get<IGpuDevice>().CreateTexture(_device, (uint)width, (uint)height, GpuFormat.Rgba8, GpuTextureUse.RenderTarget | GpuTextureUse.ShaderResource);
        Handle? surface = angle.CreateTextureSurface(Display, Config, textures.NativePointer(replacement));
        if (surface is null)
        {
            textures.Release(replacement);
            throw new InvalidOperationException("ANGLE could not create the owned D3D11 composition surface.");
        }

        if (_presentationSurface is not null)
        {
            CleanupFailed |= !angle.DestroySurface(Display, _presentationSurface);
        }

        if (_presentationPicture is not null)
        {
            ReleasePicture(_presentationPicture);
            _presentationPicture = null;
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
        Handle eglDevice = angle.CreateDevice(device.NativePointer(_device)) ?? throw Failed("import the D3D11 device");
        _eglDevice = eglDevice;
        Handle display = angle.GetPlatformDisplay(eglDevice) ?? throw Failed("create the device display");
        _display = display;
        Require(angle.Initialize(display), "initialize the device display");
        Require(angle.BindGlesApi(), "select OpenGL ES");

        // The compositor uses RGBA textures on the GPU.
        // A one-pixel pbuffer makes the context current before a window exists.
        Handle chosen = ChooseConfig(angle, display);
        _context = angle.CreateContext(display, chosen) ?? throw Failed("create the GLES3 context");
        _surface = angle.CreatePbuffer(display, chosen) ?? throw Failed("create the context surface");
        MakeCurrent();
        _skia = ServiceLookup.Get<ISkiaGpu>().Create();
    }
}
