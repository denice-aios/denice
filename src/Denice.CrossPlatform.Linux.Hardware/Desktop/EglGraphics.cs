// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IEglGraphics"/> adapter: the single owner of the EGL display, configuration, context and window
/// surface, the GLES calls, the EGL DMA-BUF image import entry points, and the Skia GL context with the orb scene. Each
/// member is one thin native step; the decisions belong to the desktop that holds the interface. It is <c>internal</c>
/// with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "EGL and Skia resources must be released on the creating graphics thread; the owner disposes them there in dependency order.")]
[SuppressMessage("Security", "S6640", Justification = "EGL extension entry points use their published C ABI and checked pointers.")]
internal sealed unsafe class EglGraphics : IEglGraphics
{
    private const uint Texture2D = 0x0DE1;
    private const uint Rgba8 = 0x8058;
    private const int EglExtensions = 0x3055;
    private const int EglNone = 0x3038;
    private static readonly int[] ConfigAttributes = [0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3033, 4, 0x3040, 0x40, EglNone];
    private static readonly int[] ContextAttributes = [0x3098, 3, EglNone];
    private static readonly int[] SurfaceAttributes = [EglNone];
    private nint _config;
    private nint _surface;
    private GRGlInterface? _gl;
    private GRContext? _skia;
    private OrbScene? _orb;
    private delegate* unmanaged<nint, nint, int, nint, int*, nint> _createImage;
    private delegate* unmanaged<nint, nint, int> _destroyImage;
    private delegate* unmanaged<uint, nint, void> _imageTarget;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private EglGraphics()
    {
    }

    /// <inheritdoc />
    public nint Display { get; private set; }

    /// <inheritdoc />
    public nint NativeContext { get; private set; }

    /// <inheritdoc />
    public int LastError => EglNative.GetError();

    /// <inheritdoc />
    public string ClientVersion => GlesNative.ClientVersion;

    /// <inheritdoc />
    public string ClientExtensions => GlesNative.ClientExtensions;

    /// <inheritdoc />
    public bool IsSkiaAbandoned => Skia.IsAbandoned;

    private GRContext Skia => _skia ?? throw new InvalidOperationException("The Skia GPU context has not been created.");

    /// <inheritdoc />
    public bool OpenDisplay(nint x11Display)
    {
        Display = EglNative.GetDisplay(x11Display);
        return Display != 0;
    }

    /// <inheritdoc />
    public bool Initialize() => EglNative.Initialize(Display, out _, out _) != 0;

    /// <inheritdoc />
    public string QueryExtensions() => Marshal.PtrToStringUTF8(EglNative.QueryString(Display, EglExtensions)) ?? string.Empty;

    /// <inheritdoc />
    public void BindGles(string displayExtensions) => GlesNative.Bind(displayExtensions);

    /// <inheritdoc />
    public bool SelectGles() => EglNative.BindApi(0x30A0) != 0;

    /// <inheritdoc />
    public bool ChooseConfig(out int count) => EglNative.ChooseConfig(Display, ConfigAttributes, out _config, 1, out count) != 0;

    /// <inheritdoc />
    public bool ReadVisual(out int visual) => EglNative.GetConfigAttribute(Display, _config, 0x302E, out visual) != 0;

    /// <inheritdoc />
    public bool CreateContext()
    {
        NativeContext = EglNative.CreateContext(Display, _config, 0, ContextAttributes);
        return NativeContext != 0;
    }

    /// <inheritdoc />
    public bool CreateWindowSurface(nuint window)
    {
        _surface = EglNative.CreateWindowSurface(Display, _config, window, SurfaceAttributes);
        return _surface != 0;
    }

    /// <inheritdoc />
    public bool MakeCurrent() => EglNative.MakeCurrent(Display, _surface, _surface, NativeContext) != 0;

    /// <inheritdoc />
    public bool ReleaseCurrent() => EglNative.MakeCurrent(Display, 0, 0, 0) != 0;

    /// <inheritdoc />
    public bool SwapBuffers() => EglNative.SwapBuffers(Display, _surface) != 0;

    /// <inheritdoc />
    public bool DestroySurface() => EglNative.DestroySurface(Display, _surface) != 0;

    /// <inheritdoc />
    public bool DestroyContext() => EglNative.DestroyContext(Display, NativeContext) != 0;

    /// <inheritdoc />
    public bool Terminate() => EglNative.Terminate(Display) != 0;

    /// <inheritdoc />
    public string ReadRenderer() => Marshal.PtrToStringUTF8(GlesNative.GetString(0x1F01)) ?? string.Empty;

    /// <inheritdoc />
    public int GlExtensionCount()
    {
        GlesNative.GetInteger(0x821D, out int count);
        return count;
    }

    /// <inheritdoc />
    public string? GlExtension(int index) => Marshal.PtrToStringUTF8(GlesNative.GetStringAt(0x1F03, checked((uint)index)));

    /// <inheritdoc />
    public uint GlError() => GlesNative.GetError();

    /// <inheritdoc />
    public void Finish() => GlesNative.Finish();

    /// <inheritdoc />
    public SkiaCreation CreateSkia()
    {
        _gl = GRGlInterface.CreateGles(EglNative.GetProcAddress);
        if (_gl.Handle == 0 || !_gl.Validate())
        {
            return SkiaCreation.IncompleteInterface;
        }

        _skia = GRContext.CreateGl(_gl);
        if (_skia.Handle == 0)
        {
            return SkiaCreation.NoContext;
        }

        _orb = OrbScene.Create(_skia);
        return SkiaCreation.Ready;
    }

    /// <inheritdoc />
    public void FlushSkia() => Skia.Flush();

    /// <inheritdoc />
    public void FlushSkiaAndWait() => Skia.Flush(true, true);

    /// <inheritdoc />
    public void ResetSkia() => Skia.ResetContext();

    /// <inheritdoc />
    public void AbandonSkia() => Skia.AbandonContext(false);

    /// <inheritdoc />
    public SKSurface? CreateWindowTarget(int width, int height)
    {
        using var target = new GRBackendRenderTarget(width, height, 0, 0, new GRGlFramebufferInfo(0, Rgba8));
        return Checked(SKSurface.Create(Skia, target, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888));
    }

    /// <inheritdoc />
    public SKSurface? CreateSurface(int width, int height) =>
        Checked(SKSurface.Create(Skia, false, new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)));

    /// <inheritdoc />
    public void DrawOrb(SKCanvas canvas, double seconds)
    {
        OrbScene orb = _orb ?? throw new InvalidOperationException("The Skia GPU context has not been created.");
        orb.Draw(canvas, seconds);
    }

    /// <inheritdoc />
    public IGpuTexture CreateTexture(int width, int height) => GpuTexture.Allocate(Skia, width, height);

    /// <inheritdoc />
    public void BindImageImport()
    {
        _createImage = (delegate* unmanaged<nint, nint, int, nint, int*, nint>)RequireProc("eglCreateImageKHR");
        _destroyImage = (delegate* unmanaged<nint, nint, int>)RequireProc("eglDestroyImageKHR");
        _imageTarget = (delegate* unmanaged<uint, nint, void>)RequireProc("glEGLImageTargetTexture2DOES");
    }

    /// <inheritdoc />
    public nint CreateDmaBufImage(int[] attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        RequireImageImport();
        fixed (int* pointer = attributes)
        {
            return _createImage(Display, 0, 0x3270, 0, pointer);
        }
    }

    /// <inheritdoc />
    public bool DestroyImage(nint image)
    {
        RequireImageImport();
        return _destroyImage(Display, image) != 0;
    }

    /// <inheritdoc />
    public uint TextureFromImage(nint image)
    {
        RequireImageImport();
        uint texture = GpuTexture.Generate();
        _imageTarget(Texture2D, image);
        return texture;
    }

    /// <inheritdoc />
    public void DeleteTexture(uint texture) => GlesNative.DeleteTextures(1, in texture);

    /// <inheritdoc />
    public SKImage? WrapTexture(uint texture, int width, int height)
    {
        // The backend texture is a description Skia copies into the image, so it is released here.
        using var backend = new GRBackendTexture(width, height, false, new GRGlTextureInfo(Texture2D, texture, Rgba8));
        return SKImage.FromTexture(Skia, backend, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888, SKAlphaType.Premul);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _orb?.Dispose();
        _skia?.Dispose();
        _gl?.Dispose();
        _orb = null;
        _skia = null;
        _gl = null;
    }

    /// <summary>Creates the adapter with no native resources yet; the owner drives each native step.</summary>
    /// <returns>The adapter, as its interface.</returns>
    internal static IEglGraphics Create() => new EglGraphics();

    private static SKSurface? Checked(SKSurface surface)
    {
        if (surface.Handle == 0)
        {
            surface.Dispose();
            return null;
        }

        return surface;
    }

    private static nint RequireProc(string name)
    {
        nint pointer = EglNative.GetProcAddress(name);
        return pointer != 0 ? pointer : throw new NotSupportedException("EGL did not expose " + name + ".");
    }

    private void RequireImageImport()
    {
        if (_createImage is null)
        {
            throw new InvalidOperationException("The EGL DMA-BUF image import was used before its entry points were bound.");
        }
    }
}
