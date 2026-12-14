// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IEglGraphics"/> adapter and the native owner of libEGL and libGLESv2: the single owner of the EGL
/// display, configuration, context and window surface, the GLES functions (resolved through eglGetProcAddress and called
/// as managed delegates, so no unsafe code), the EGL DMA-BUF image import entry points, and the Skia GL context. Each member is one thin native step; the decisions belong to the desktop that gets the interface. It is
/// made only in this assembly's <see cref="Registration.Register"/> and handed out by the lookup as its interface.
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
    private const uint Framebuffer = 0x8D40;
    private static readonly int[] ConfigAttributes = [0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3033, 4, 0x3040, 0x40, EglNone];
    private static readonly int[] ContextAttributes = [0x3098, 3, EglNone];
    private static readonly int[] SurfaceAttributes = [EglNone];
    private static readonly int[] PbufferAttributes = [0x3057, 1, 0x3056, 1, EglNone];
    private nint _display;
    private nint _context;
    private nint _config;
    private nint _surface;
    private GlesFunctions? _gles;
    private GRGlInterface? _gl;
    private GRContext? _skia;
    private CreateImageFunction? _createImage;
    private DestroyImageFunction? _destroyImage;
    private ImageTargetFunction? _imageTarget;

    /// <summary>Initializes a new instance of the <see cref="EglGraphics"/> class with no native resources yet; the desktop
    /// drives each native step. Made only in <see cref="Registration.Register"/>.</summary>
    internal EglGraphics()
    {
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint CreateImageFunction(nint display, nint context, int target, nint buffer, [In] int[] attributes);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DestroyImageFunction(nint display, nint image);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ImageTargetFunction(uint target, nint image);

    /// <inheritdoc />
    public Handle? Display { get; private set; }

    /// <inheritdoc />
    public Handle? NativeContext { get; private set; }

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
    public bool OpenDisplay(Handle x11Display)
    {
        _display = EglGetDisplay(OwnHandles.Pointer<X11Connection>(x11Display));
        Display = _display != 0 ? new EglDisplay(_display) : null;
        return _display != 0;
    }

    /// <inheritdoc />
    public bool Initialize() => EglInitialize(_display, out _, out _) != 0;

    /// <inheritdoc />
    public string QueryExtensions() => Marshal.PtrToStringUTF8(EglQueryString(_display, EglExtensions)) ?? string.Empty;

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
            Resolve<GlesFunctions.TextureStorageFunction>("glTexStorage2D"),
            Resolve<GlesFunctions.FlushFunction>("glFlush"),
            Resolve<GlesFunctions.FenceSyncFunction>("glFenceSync"),
            Resolve<GlesFunctions.ClientWaitSyncFunction>("glClientWaitSync"),
            Resolve<GlesFunctions.DeleteSyncFunction>("glDeleteSync"),
            Resolve<GlesFunctions.GenFramebuffersFunction>("glGenFramebuffers"),
            Resolve<GlesFunctions.BindFramebufferFunction>("glBindFramebuffer"),
            Resolve<GlesFunctions.FramebufferTextureFunction>("glFramebufferTexture2D"),
            Resolve<GlesFunctions.CheckFramebufferStatusFunction>("glCheckFramebufferStatus"),
            Resolve<GlesFunctions.DeleteFramebuffersFunction>("glDeleteFramebuffers"),
            Resolve<GlesFunctions.ClearColorFunction>("glClearColor"),
            Resolve<GlesFunctions.ClearFunction>("glClear"));
    }

    /// <inheritdoc />
    public bool SelectGles() => EglBindApi(0x30A0) != 0;

    /// <inheritdoc />
    public bool ChooseConfig(out int count) => EglChooseConfig(_display, ConfigAttributes, out _config, 1, out count) != 0;

    /// <inheritdoc />
    public bool ReadVisual(out int visual) => EglGetConfigAttribute(_display, _config, 0x302E, out visual) != 0;

    /// <inheritdoc />
    public bool ReadSurfaceTypes(out int surfaceTypes) => EglGetConfigAttribute(_display, _config, 0x3033, out surfaceTypes) != 0;

    /// <inheritdoc />
    public bool CreateContext()
    {
        _context = EglCreateContext(_display, _config, 0, ContextAttributes);
        NativeContext = _context != 0 ? new EglContext(_context) : null;
        return _context != 0;
    }

    /// <inheritdoc />
    public Handle? CreateImportContext()
    {
        nint context = EglCreateContext(_display, _config, _context, ContextAttributes);
        return context != 0 ? new EglImport(new EglImportState(context)) : null;
    }

    /// <inheritdoc />
    public bool CreateImportPbuffer(Handle import)
    {
        EglImportState state = OwnHandles.State<EglImportState>(import);
        state.Surface = EglCreatePbufferSurface(_display, _config, PbufferAttributes);
        return state.Surface != 0;
    }

    /// <inheritdoc />
    public bool MakeImportCurrent(Handle import)
    {
        EglImportState state = OwnHandles.State<EglImportState>(import);
        return EglMakeCurrent(_display, state.Surface, state.Surface, state.Context) != 0;
    }

    /// <inheritdoc />
    public SkiaCreation CreateImportSkia(Handle import)
    {
        EglImportState state = OwnHandles.State<EglImportState>(import);
        SkiaCreation created = NewSkia(out GRGlInterface gl, out GRContext? skia);
        state.Gl = gl;
        state.Skia = skia;
        return created;
    }

    /// <inheritdoc />
    public void ReleaseImportSkia(Handle import)
    {
        EglImportState state = OwnHandles.State<EglImportState>(import);
        state.Skia?.Dispose();
        state.Gl?.Dispose();
        state.Skia = null;
        state.Gl = null;
    }

    /// <inheritdoc />
    public bool DestroyImportPbuffer(Handle import)
    {
        EglImportState state = OwnHandles.State<EglImportState>(import);
        bool destroyed = EglDestroySurface(_display, state.Surface) != 0;
        state.Surface = 0;
        return destroyed;
    }

    /// <inheritdoc />
    public bool DestroyImportContext(Handle import)
    {
        EglImportState state = OwnHandles.State<EglImportState>(import);
        bool destroyed = EglDestroyContext(_display, state.Context) != 0;
        state.Context = 0;
        return destroyed;
    }

    /// <inheritdoc />
    public bool CreateWindowSurface(Handle window)
    {
        _surface = EglCreateWindowSurface(_display, _config, OwnHandles.Value<X11WindowReference, X11WindowState>(window).Window, SurfaceAttributes);
        return _surface != 0;
    }

    /// <inheritdoc />
    public bool MakeCurrent() => EglMakeCurrent(_display, _surface, _surface, _context) != 0;

    /// <inheritdoc />
    public bool ReleaseCurrent() => EglMakeCurrent(_display, 0, 0, 0) != 0;

    /// <inheritdoc />
    public bool SwapBuffers() => EglSwapBuffers(_display, _surface) != 0;

    /// <inheritdoc />
    public bool DestroySurface() => EglDestroySurface(_display, _surface) != 0;

    /// <inheritdoc />
    public bool DestroyContext() => EglDestroyContext(_display, _context) != 0;

    /// <inheritdoc />
    public bool Terminate() => EglTerminate(_display) != 0;

    /// <inheritdoc />
    public string ReadRenderer() => ReadGlString(0x1F01);

    /// <inheritdoc />
    public string ReadVersion() => ReadGlString(0x1F02);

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
    public void Flush() => Gles.Flush();

    /// <inheritdoc />
    public Handle? FenceSync()
    {
        nint sync = Gles.FenceSync(0x9117, 0);
        return sync != 0 ? new GlSync(sync) : null;
    }

    /// <inheritdoc />
    public GlSyncWait ClientWaitSync(Handle sync, bool flushFirst, ulong timeoutNanoseconds) =>
        WaitSync(OwnHandles.Pointer<GlSync>(sync), flushFirst, timeoutNanoseconds);

    /// <inheritdoc />
    public void DeleteSync(Handle sync) => Gles.DeleteSync(OwnHandles.Pointer<GlSync>(sync));

    /// <inheritdoc />
    public uint CreateFramebuffer(uint texture)
    {
        Gles.GenFramebuffers(1, out uint framebuffer);
        Gles.BindFramebuffer(Framebuffer, framebuffer);
        Gles.FramebufferTexture(Framebuffer, 0x8CE0, Texture2D, texture, 0);
        return framebuffer;
    }

    /// <inheritdoc />
    public uint FramebufferStatus() => Gles.CheckFramebufferStatus(Framebuffer);

    /// <inheritdoc />
    public void Clear(SKColor color)
    {
        Gles.ClearColor(color.Red / 255f, color.Green / 255f, color.Blue / 255f, color.Alpha / 255f);
        Gles.Clear(0x4000);
    }

    /// <inheritdoc />
    public void DeleteFramebuffer(uint framebuffer)
    {
        Gles.BindFramebuffer(Framebuffer, 0);
        Gles.DeleteFramebuffers(1, in framebuffer);
    }

    /// <inheritdoc />
    public SkiaCreation CreateSkia() => NewSkia(out _gl, out _skia);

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
    public GpuTexture CreateTexture(int width, int height)
    {
        uint name = Generate();
        Gles.TextureStorage(Texture2D, 1, Rgba8, width, height);
        return new GpuTexture(name, width, height);
    }

    /// <inheritdoc />
    public bool WrapOwnedTexture(GpuTexture texture) => Wrap(Skia, texture);

    /// <inheritdoc />
    public bool WrapImportTexture(Handle import, GpuTexture texture) => Wrap(ImportSkia(import), texture);

    /// <inheritdoc />
    public GlSyncWait CopyToTexture(Handle import, uint source, GpuTexture target, ulong timeoutNanoseconds)
    {
        ArgumentNullException.ThrowIfNull(target);
        GRContext skia = ImportSkia(import);
        SKSurface surface = target.Surface ?? throw new InvalidOperationException("The target texture is not wrapped on the import side.");

        // Binding the EGL image to its texture changed GL state outside Skia.
        skia.ResetContext();
        using (var backend = new GRBackendTexture(target.Width, target.Height, false, new GRGlTextureInfo(Texture2D, source, Rgba8)))
        using (SKImage? image = SKImage.FromTexture(skia, backend, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888, SKAlphaType.Premul))
        {
            if (image is null)
            {
                return GlSyncWait.WaitFailed;
            }

            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
            surface.Flush();
        }

        nint fence = Gles.FenceSync(0x9117, 0);
        if (fence == 0)
        {
            return GlSyncWait.WaitFailed;
        }

        GlSyncWait waited = WaitSync(fence, true, timeoutNanoseconds);
        Gles.DeleteSync(fence);
        return waited;
    }

    /// <inheritdoc />
    public void DeleteOwnedTexture(GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        texture.Surface?.Dispose();
        texture.Backend?.Dispose();
        texture.Surface = null;
        texture.Backend = null;
        if (texture.Name != 0)
        {
            uint name = texture.Name;
            Gles.DeleteTextures(1, in name);
            texture.Name = 0;
        }
    }

    /// <inheritdoc />
    public void BindImageImport()
    {
        _createImage = Resolve<CreateImageFunction>("eglCreateImageKHR");
        _destroyImage = Resolve<DestroyImageFunction>("eglDestroyImageKHR");
        _imageTarget = Resolve<ImageTargetFunction>("glEGLImageTargetTexture2DOES");
    }

    /// <inheritdoc />
    public Handle? CreateDmaBufImage(int[] attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        CreateImageFunction createImage = _createImage ?? throw ImageImportUnbound();
        nint image = createImage(_display, 0, 0x3270, 0, attributes);
        return image != 0 ? new EglImage(image) : null;
    }

    /// <inheritdoc />
    public bool DestroyImage(Handle image)
    {
        DestroyImageFunction destroyImage = _destroyImage ?? throw ImageImportUnbound();
        return destroyImage(_display, OwnHandles.Pointer<EglImage>(image)) != 0;
    }

    /// <inheritdoc />
    public uint TextureFromImage(Handle image)
    {
        ImageTargetFunction imageTarget = _imageTarget ?? throw ImageImportUnbound();
        nint pointer = OwnHandles.Pointer<EglImage>(image);
        uint texture = Generate();
        imageTarget(Texture2D, pointer);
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
    public void ReleaseSkia()
    {
        _skia?.Dispose();
        _gl?.Dispose();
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

    private static SkiaCreation NewSkia(out GRGlInterface gl, out GRContext? skia)
    {
        skia = null;
        gl = GRGlInterface.CreateGles(EglGetProcAddress);
        if (gl.Handle == 0 || !gl.Validate())
        {
            return SkiaCreation.IncompleteInterface;
        }

        skia = GRContext.CreateGl(gl);
        return skia.Handle == 0 ? SkiaCreation.NoContext : SkiaCreation.Ready;
    }

    private static GRContext ImportSkia(Handle import) =>
        OwnHandles.State<EglImportState>(import).Skia ?? throw new InvalidOperationException("The import side's Skia GPU context has not been created.");

    private static bool Wrap(GRContext skia, GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        texture.Backend = new GRBackendTexture(texture.Width, texture.Height, false, new GRGlTextureInfo(Texture2D, texture.Name, Rgba8));
        SKSurface surface = SKSurface.Create(skia, texture.Backend, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888);
        if (surface.Handle == 0)
        {
            surface.Dispose();
            return false;
        }

        texture.Surface = surface;
        return true;
    }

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

    // Generates one texture with linear filtering and edge clamping, bound to GL_TEXTURE_2D; zero when GLES generated none.
    private uint Generate()
    {
        Gles.GenTextures(1, out uint texture);
        Gles.BindTexture(Texture2D, texture);
        Gles.TexParameter(Texture2D, 0x2801, 0x2601);
        Gles.TexParameter(Texture2D, 0x2800, 0x2601);
        Gles.TexParameter(Texture2D, 0x2802, 0x812F);
        Gles.TexParameter(Texture2D, 0x2803, 0x812F);
        return texture;
    }

    // glClientWaitSync on a sync object this adapter made; a zero timeout only polls it.
    private GlSyncWait WaitSync(nint sync, bool flushFirst, ulong timeoutNanoseconds) =>
        Gles.ClientWaitSync(sync, flushFirst ? 1u : 0u, timeoutNanoseconds) switch
        {
            0x911A => GlSyncWait.AlreadySignaled,
            0x911B => GlSyncWait.TimeoutExpired,
            0x911C => GlSyncWait.ConditionSatisfied,
            _ => GlSyncWait.WaitFailed,
        };

    private string ReadGlString(uint name) => Marshal.PtrToStringUTF8(Gles.GetString(name)) ?? string.Empty;
}
