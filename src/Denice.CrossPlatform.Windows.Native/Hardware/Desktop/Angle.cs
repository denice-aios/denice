// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IAngle"/> adapter: the owner of <c>av_libglesv2</c> in the native owner table (the stock combined
/// ANGLE library shipped for Windows x64 and ARM64). Its imports are its own private members, and it is the single owner of
/// the EGL and GLES constants and attribute lists the compositor passes to ANGLE. It holds no state. It is made only in
/// this assembly's <see cref="Registration.Register"/> and handed out only as its interface. A step that acts on a display,
/// device, context, surface or image refuses a missing handle, or one of another kind, before the native call: the
/// compositor never passes one.
/// </summary>
internal sealed partial class Angle : IAngle
{
    private const string Library = "av_libglesv2";
    private const int EglD3D11DeviceAngle = 0x33A1;
    private const int EglPlatformDeviceExt = 0x313F;
    private const int EglOpenGlEsApi = 0x30A0;
    private const uint EglD3DTextureAngle = 0x33A3;

    // EGL_D3D11_TEXTURE_ANGLE (EGL_ANGLE_image_d3d11_texture). EGL_D3D_TEXTURE_ANGLE (0x33A3) is only a pbuffer
    // client-buffer type; eglCreateImageKHR rejects it with EGL_BAD_PARAMETER (run 45906718383).
    private const uint EglD3D11TextureAngle = 0x3484;
    private const uint GlTexture2D = 0x0DE1;
    private const uint GlTextureMinFilter = 0x2801;
    private const uint GlTextureMagFilter = 0x2800;
    private const int GlLinear = 0x2601;
    private const int EglNone = 0x3038;

    // The compositor uses RGBA textures on the GPU: red, green, blue and alpha 8, pbuffer and window surfaces, GLES3.
    private static readonly int[] ConfigAttributes = [0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3033, 5, 0x3040, 0x40, EglNone];
    private static readonly int[] ContextAttributes = [0x3098, 3, EglNone];
    private static readonly int[] PbufferAttributes = [0x3057, 1, 0x3056, 1, EglNone];
    private static readonly int[] NoAttributes = [EglNone];

    /// <summary>Initializes a new instance of the <see cref="Angle"/> class.</summary>
    internal Angle()
    {
    }

    /// <inheritdoc />
    public Handle? CreateDevice(Handle d3dDevice) =>
        Made(EglCreateDevice(EglD3D11DeviceAngle, OwnHandles.Pointer<Direct3DDevicePointer>(d3dDevice), 0), device => new AngleDevice(device));

    /// <inheritdoc />
    public Handle? GetPlatformDisplay(Handle device) =>
        Made(EglGetPlatformDisplay(EglPlatformDeviceExt, OwnHandles.Pointer<AngleDevice>(device), 0), display => new AngleDisplay(display));

    /// <inheritdoc />
    public bool Initialize(Handle display) => EglInitialize(OwnHandles.Pointer<AngleDisplay>(display), out _, out _) != 0;

    /// <inheritdoc />
    public bool BindGlesApi() => EglBindApi(EglOpenGlEsApi) != 0;

    /// <inheritdoc />
    public bool ChooseConfig(Handle display, out Handle? config, out int count)
    {
        bool chosen = EglChooseConfig(OwnHandles.Pointer<AngleDisplay>(display), ConfigAttributes, out nint native, 1, out count) != 0;
        config = Made(native, value => new AngleConfig(value));
        return chosen;
    }

    /// <inheritdoc />
    public Handle? CreateContext(Handle display, Handle config) =>
        Made(EglCreateContext(OwnHandles.Pointer<AngleDisplay>(display), OwnHandles.Pointer<AngleConfig>(config), 0, ContextAttributes), context => new AngleContext(context));

    /// <inheritdoc />
    public Handle? CreatePbuffer(Handle display, Handle config) => Surface(EglCreatePbuffer(OwnHandles.Pointer<AngleDisplay>(display), OwnHandles.Pointer<AngleConfig>(config), PbufferAttributes));

    /// <inheritdoc />
    public Handle? CreateWindowSurface(Handle display, Handle config, Handle window) =>
        Surface(EglCreateWindowSurface(OwnHandles.Pointer<AngleDisplay>(display), OwnHandles.Pointer<AngleConfig>(config), OwnHandles.State<Win32WindowState>(window).Window, NoAttributes));

    /// <inheritdoc />
    public Handle? CreateTextureSurface(Handle display, Handle config, Handle texture) =>
        Surface(EglCreateTextureSurface(OwnHandles.Pointer<AngleDisplay>(display), EglD3DTextureAngle, OwnHandles.Pointer<Direct3DTexturePointer>(texture), OwnHandles.Pointer<AngleConfig>(config), NoAttributes));

    /// <inheritdoc />
    public bool MakeCurrent(Handle display, Handle? surface, Handle? context)
    {
        nint drawn = surface is null ? 0 : OwnHandles.Pointer<AngleSurface>(surface);
        return EglMakeCurrent(OwnHandles.Pointer<AngleDisplay>(display), drawn, drawn, context is null ? 0 : OwnHandles.Pointer<AngleContext>(context)) != 0;
    }

    /// <inheritdoc />
    public bool SwapBuffers(Handle display, Handle surface) => EglSwapBuffers(OwnHandles.Pointer<AngleDisplay>(display), OwnHandles.Pointer<AngleSurface>(surface)) != 0;

    /// <inheritdoc />
    public bool DestroySurface(Handle display, Handle surface) => EglDestroySurface(OwnHandles.Pointer<AngleDisplay>(display), OwnHandles.Pointer<AngleSurface>(surface)) != 0;

    /// <inheritdoc />
    public bool DestroyContext(Handle display, Handle context) => EglDestroyContext(OwnHandles.Pointer<AngleDisplay>(display), OwnHandles.Pointer<AngleContext>(context)) != 0;

    /// <inheritdoc />
    public bool Terminate(Handle display) => EglTerminate(OwnHandles.Pointer<AngleDisplay>(display)) != 0;

    /// <inheritdoc />
    public bool ReleaseDevice(Handle device) => EglReleaseDevice(OwnHandles.Pointer<AngleDevice>(device)) != 0;

    /// <inheritdoc />
    public int GetError() => EglGetError();

    /// <inheritdoc />
    public nint GetProcAddress(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return EglGetProcAddress(name);
    }

    /// <inheritdoc />
    public Handle? CreateTextureImage(Handle display, Handle texture) =>
        Made(EglCreateImage(OwnHandles.Pointer<AngleDisplay>(display), 0, EglD3D11TextureAngle, OwnHandles.Pointer<Direct3DTexturePointer>(texture), NoAttributes), image => new AngleImage(image));

    /// <inheritdoc />
    public bool DestroyImage(Handle display, Handle image) => EglDestroyImage(OwnHandles.Pointer<AngleDisplay>(display), OwnHandles.Pointer<AngleImage>(image)) != 0;

    /// <inheritdoc />
    public uint BindImageTexture(Handle image)
    {
        nint bound = OwnHandles.Pointer<AngleImage>(image);
        GlGenTextures(1, out uint name);
        GlBindTexture(GlTexture2D, name);
        GlTexParameter(GlTexture2D, GlTextureMinFilter, GlLinear);
        GlTexParameter(GlTexture2D, GlTextureMagFilter, GlLinear);
        GlBindImage(GlTexture2D, bound);
        return name;
    }

    /// <inheritdoc />
    public uint GlError() => GlGetError();

    /// <inheritdoc />
    public void Finish() => GlFinish();

    /// <inheritdoc />
    public void DeleteTexture(uint texture)
    {
        // Texture name zero is GLES's default texture, never one this owner generated.
        ArgumentOutOfRangeException.ThrowIfZero(texture);
        GlDeleteTextures(1, in texture);
    }

    private static Handle? Surface(nint surface) => Made(surface, value => new AngleSurface(value));

    private static Handle? Made(nint value, Func<nint, Handle> kind) => value == 0 ? null : kind(value);

    [LibraryImport(Library, EntryPoint = "EGL_CreateDeviceANGLE")]
    private static partial nint EglCreateDevice(int type, nint device, nint attributes);

    [LibraryImport(Library, EntryPoint = "EGL_ReleaseDeviceANGLE")]
    private static partial int EglReleaseDevice(nint device);

    [LibraryImport(Library, EntryPoint = "EGL_GetPlatformDisplayEXT")]
    private static partial nint EglGetPlatformDisplay(int platform, nint device, nint attributes);

    [LibraryImport(Library, EntryPoint = "EGL_Initialize")]
    private static partial int EglInitialize(nint display, out int major, out int minor);

    [LibraryImport(Library, EntryPoint = "EGL_Terminate")]
    private static partial int EglTerminate(nint display);

    [LibraryImport(Library, EntryPoint = "EGL_BindAPI")]
    private static partial int EglBindApi(int api);

    [LibraryImport(Library, EntryPoint = "EGL_ChooseConfig")]
    private static partial int EglChooseConfig(nint display, [In] int[] attributes, out nint config, int size, out int count);

    [LibraryImport(Library, EntryPoint = "EGL_CreateContext")]
    private static partial nint EglCreateContext(nint display, nint config, nint shared, [In] int[] attributes);

    [LibraryImport(Library, EntryPoint = "EGL_DestroyContext")]
    private static partial int EglDestroyContext(nint display, nint context);

    [LibraryImport(Library, EntryPoint = "EGL_CreatePbufferSurface")]
    private static partial nint EglCreatePbuffer(nint display, nint config, [In] int[] attributes);

    [LibraryImport(Library, EntryPoint = "EGL_DestroySurface")]
    private static partial int EglDestroySurface(nint display, nint surface);

    [LibraryImport(Library, EntryPoint = "EGL_MakeCurrent")]
    private static partial int EglMakeCurrent(nint display, nint draw, nint read, nint context);

    [LibraryImport(Library, EntryPoint = "EGL_GetError")]
    private static partial int EglGetError();

    [LibraryImport(Library, EntryPoint = "EGL_GetProcAddress", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint EglGetProcAddress(string name);

    [LibraryImport(Library, EntryPoint = "EGL_CreateWindowSurface")]
    private static partial nint EglCreateWindowSurface(nint display, nint config, nint window, [In] int[] attributes);

    [LibraryImport(Library, EntryPoint = "EGL_SwapBuffers")]
    private static partial int EglSwapBuffers(nint display, nint surface);

    [LibraryImport(Library, EntryPoint = "EGL_CreateImageKHR")]
    private static partial nint EglCreateImage(nint display, nint context, uint target, nint buffer, [In] int[] attributes);

    [LibraryImport(Library, EntryPoint = "EGL_DestroyImageKHR")]
    private static partial int EglDestroyImage(nint display, nint image);

    [LibraryImport(Library, EntryPoint = "EGL_CreatePbufferFromClientBuffer")]
    private static partial nint EglCreateTextureSurface(nint display, uint type, nint buffer, nint config, [In] int[] attributes);

    [LibraryImport(Library, EntryPoint = "glGenTextures")]
    private static partial void GlGenTextures(int count, out uint texture);

    [LibraryImport(Library, EntryPoint = "glDeleteTextures")]
    private static partial void GlDeleteTextures(int count, in uint texture);

    [LibraryImport(Library, EntryPoint = "glBindTexture")]
    private static partial void GlBindTexture(uint target, uint texture);

    [LibraryImport(Library, EntryPoint = "glTexParameteri")]
    private static partial void GlTexParameter(uint target, uint name, int value);

    [LibraryImport(Library, EntryPoint = "glEGLImageTargetTexture2DOES")]
    private static partial void GlBindImage(uint target, nint image);

    [LibraryImport(Library, EntryPoint = "glFinish")]
    private static partial void GlFinish();

    [LibraryImport(Library, EntryPoint = "glGetError")]
    private static partial uint GlGetError();
}
