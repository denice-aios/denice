// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IEglGraphics"/> adapter and the native owner of libEGL and libGLESv2: the single owner of the EGL
/// display, configuration, context and window surface, the GLES functions (resolved through eglGetProcAddress and called
/// as managed delegates, so no unsafe code), the EGL DMA-BUF image import entry points, and the Skia GL context with the
/// orb scene. Each member is one thin native step; the decisions belong to the desktop that holds the interface. It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed partial class EglGraphics : IEglGraphics
{
    private const uint Texture2D = 0x0DE1;
    private const uint Rgba8 = 0x8058;
    private const int EglVersion = 0x3054;
    private const int EglExtensions = 0x3055;
    private const int EglNone = 0x3038;
    private const string DisplayExtension = "EGL_KHR_get_all_proc_addresses";
    private const string ClientExtension = "EGL_KHR_client_get_all_proc_addresses";
    private static readonly int[] ConfigAttributes = [0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3033, 4, 0x3040, 0x40, EglNone];
    private static readonly int[] ContextAttributes = [0x3098, 3, EglNone];
    private static readonly int[] SurfaceAttributes = [EglNone];
    private nint _config;
    private nint _surface;
    private GlesFunctions? _gles;
    private GRGlInterface? _gl;
    private GRContext? _skia;
    private OrbScene? _orb;
    private CreateImageFunction? _createImage;
    private DestroyImageFunction? _destroyImage;
    private ImageTargetFunction? _imageTarget;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private EglGraphics()
    {
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint CreateImageFunction(nint display, nint context, int target, nint buffer, [In] int[] attributes);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DestroyImageFunction(nint display, nint image);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ImageTargetFunction(uint target, nint image);

    /// <inheritdoc />
    public nint Display { get; private set; }

    /// <inheritdoc />
    public nint NativeContext { get; private set; }

    /// <inheritdoc />
    public int LastError => EglGetError();

    /// <inheritdoc />
    public string ClientVersion { get; private set; } = string.Empty;

    /// <inheritdoc />
    public string ClientExtensions { get; private set; } = string.Empty;

    /// <inheritdoc />
    public bool IsSkiaAbandoned => Skia.IsAbandoned;

    private GRContext Skia => _skia ?? throw new InvalidOperationException("The Skia GPU context has not been created.");

    // A GLES call before the functions were bound is a programming error, not a missing library.
    private GlesFunctions Gles => _gles ?? throw new InvalidOperationException("OpenGL ES functions were used before EGL initialization bound them.");

    /// <inheritdoc />
    public bool OpenDisplay(nint x11Display)
    {
        Display = EglGetDisplay(x11Display);
        return Display != 0;
    }

    /// <inheritdoc />
    public bool Initialize() => EglInitialize(Display, out _, out _) != 0;

    /// <inheritdoc />
    public string QueryExtensions() => Marshal.PtrToStringUTF8(EglQueryString(Display, EglExtensions)) ?? string.Empty;

    /// <inheritdoc />
    public void BindGles(string displayExtensions)
    {
        ArgumentNullException.ThrowIfNull(displayExtensions);

        // EGL_NO_DISPLAY: the client version and, from EGL 1.5 or with EGL_EXT_client_extensions, the client extensions.
        ClientVersion = Marshal.PtrToStringUTF8(EglQueryString(0, EglVersion)) ?? string.Empty;
        ClientExtensions = Marshal.PtrToStringUTF8(EglQueryString(0, EglExtensions)) ?? string.Empty;
        if (!GuaranteesAllProcAddresses(ClientVersion, ClientExtensions, displayExtensions))
        {
            throw new NotSupportedException(string.Create(CultureInfo.InvariantCulture, $"DENICE requires EGL 1.5, {ClientExtension} or {DisplayExtension} to resolve OpenGL ES functions through eglGetProcAddress; this EGL reports client version \"{ClientVersion}\" without either extension."));
        }

        _gles = new GlesFunctions(
            Resolve<GlesFunctions.GetStringFunction>("glGetString"),
            Resolve<GlesFunctions.GetErrorFunction>("glGetError"),
            Resolve<GlesFunctions.GenTexturesFunction>("glGenTextures"),
            Resolve<GlesFunctions.DeleteTexturesFunction>("glDeleteTextures"),
            Resolve<GlesFunctions.BindTextureFunction>("glBindTexture"),
            Resolve<GlesFunctions.TexParameterFunction>("glTexParameteri"),
            Resolve<GlesFunctions.FinishFunction>("glFinish"),
            Resolve<GlesFunctions.GetIntegerFunction>("glGetIntegerv"),
            Resolve<GlesFunctions.GetStringAtFunction>("glGetStringi"),
            Resolve<GlesFunctions.TextureStorageFunction>("glTexStorage2D"));
    }

    /// <inheritdoc />
    public bool SelectGles() => EglBindApi(0x30A0) != 0;

    /// <inheritdoc />
    public bool ChooseConfig(out int count) => EglChooseConfig(Display, ConfigAttributes, out _config, 1, out count) != 0;

    /// <inheritdoc />
    public bool ReadVisual(out int visual) => EglGetConfigAttribute(Display, _config, 0x302E, out visual) != 0;

    /// <inheritdoc />
    public bool CreateContext()
    {
        NativeContext = EglCreateContext(Display, _config, 0, ContextAttributes);
        return NativeContext != 0;
    }

    /// <inheritdoc />
    public bool CreateWindowSurface(nuint window)
    {
        _surface = EglCreateWindowSurface(Display, _config, window, SurfaceAttributes);
        return _surface != 0;
    }

    /// <inheritdoc />
    public bool MakeCurrent() => EglMakeCurrent(Display, _surface, _surface, NativeContext) != 0;

    /// <inheritdoc />
    public bool ReleaseCurrent() => EglMakeCurrent(Display, 0, 0, 0) != 0;

    /// <inheritdoc />
    public bool SwapBuffers() => EglSwapBuffers(Display, _surface) != 0;

    /// <inheritdoc />
    public bool DestroySurface() => EglDestroySurface(Display, _surface) != 0;

    /// <inheritdoc />
    public bool DestroyContext() => EglDestroyContext(Display, NativeContext) != 0;

    /// <inheritdoc />
    public bool Terminate() => EglTerminate(Display) != 0;

    /// <inheritdoc />
    public string ReadRenderer() => Marshal.PtrToStringUTF8(Gles.GetString(0x1F01)) ?? string.Empty;

    /// <inheritdoc />
    public int GlExtensionCount()
    {
        Gles.GetInteger(0x821D, out int count);
        return count;
    }

    /// <inheritdoc />
    public string? GlExtension(int index) => Marshal.PtrToStringUTF8(Gles.GetStringAt(0x1F03, checked((uint)index)));

    /// <inheritdoc />
    public uint GlError() => Gles.GetError();

    /// <inheritdoc />
    public void Finish() => Gles.Finish();

    /// <inheritdoc />
    public SkiaCreation CreateSkia()
    {
        _gl = GRGlInterface.CreateGles(EglGetProcAddress);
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
    public IGpuTexture CreateTexture(int width, int height) => GpuTexture.Allocate(Gles, Skia, width, height);

    /// <inheritdoc />
    public void BindImageImport()
    {
        _createImage = Resolve<CreateImageFunction>("eglCreateImageKHR");
        _destroyImage = Resolve<DestroyImageFunction>("eglDestroyImageKHR");
        _imageTarget = Resolve<ImageTargetFunction>("glEGLImageTargetTexture2DOES");
    }

    /// <inheritdoc />
    public nint CreateDmaBufImage(int[] attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        CreateImageFunction createImage = _createImage ?? throw ImageImportUnbound();
        return createImage(Display, 0, 0x3270, 0, attributes);
    }

    /// <inheritdoc />
    public bool DestroyImage(nint image)
    {
        DestroyImageFunction destroyImage = _destroyImage ?? throw ImageImportUnbound();
        return destroyImage(Display, image) != 0;
    }

    /// <inheritdoc />
    public uint TextureFromImage(nint image)
    {
        ImageTargetFunction imageTarget = _imageTarget ?? throw ImageImportUnbound();
        uint texture = GpuTexture.Generate(Gles);
        imageTarget(Texture2D, image);
        return texture;
    }

    /// <inheritdoc />
    public void DeleteTexture(uint texture) => Gles.DeleteTextures(1, in texture);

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

    /// <summary>Whether EGL guarantees core client-API functions through eglGetProcAddress.</summary>
    /// <param name="clientVersion">The EGL_NO_DISPLAY EGL_VERSION string, such as "1.5 libglvnd".</param>
    /// <param name="clientExtensions">The EGL_NO_DISPLAY EGL_EXTENSIONS string, or empty.</param>
    /// <param name="displayExtensions">The display's EGL_EXTENSIONS string.</param>
    /// <returns>Whether EGL 1.5 or either get-all-proc-addresses extension holds.</returns>
    internal static bool GuaranteesAllProcAddresses(string clientVersion, string clientExtensions, string displayExtensions) =>
        AtLeast15(clientVersion) || HasExtension(clientExtensions, ClientExtension) || HasExtension(displayExtensions, DisplayExtension);

    /// <summary>Creates the adapter with no native resources yet; the owner drives each native step.</summary>
    /// <returns>The adapter, as its interface.</returns>
    internal static IEglGraphics Create() => new EglGraphics();

    private static bool AtLeast15(string version)
    {
        // "major.minor" followed by vendor text, per EGL section 3.3.
        string[] parts = version.Split(' ', 2)[0].Split('.');
        return parts.Length >= 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor)
            && (major > 1 || (major == 1 && minor >= 5));
    }

    private static bool HasExtension(string extensions, string name) =>
        extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(name, StringComparer.Ordinal);

    private static SKSurface? Checked(SKSurface surface)
    {
        if (surface.Handle == 0)
        {
            surface.Dispose();
            return null;
        }

        return surface;
    }

    // Off the real-time path: each EGL or GLES function is resolved once and called through its managed delegate.
    private static TFunction Resolve<TFunction>(string name)
        where TFunction : Delegate
    {
        nint pointer = EglGetProcAddress(name);
        return pointer != 0
            ? Marshal.GetDelegateForFunctionPointer<TFunction>(pointer)
            : throw new NotSupportedException("EGL did not expose " + name + ".");
    }

    private static InvalidOperationException ImageImportUnbound() =>
        new("The EGL DMA-BUF image import was used before its entry points were bound.");
}
