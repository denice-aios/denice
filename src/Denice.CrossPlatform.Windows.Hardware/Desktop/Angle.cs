// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IAngle"/> adapter: the owner of <c>av_libglesv2</c> in the native owner table (the stock combined
/// ANGLE library shipped for Windows x64 and ARM64). Its imports are its own private members, and it is the single owner of
/// the EGL and GLES constants and attribute lists the compositor passes to ANGLE. It holds no state. It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface. A step that acts on a display,
/// device, context, surface or image refuses a zero handle before the native call: the compositor never passes one.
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

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private Angle()
    {
    }

    /// <inheritdoc />
    public nint CreateDevice(nint d3dDevice) => EglCreateDevice(EglD3D11DeviceAngle, d3dDevice, 0);

    /// <inheritdoc />
    public nint GetPlatformDisplay(nint device) => EglGetPlatformDisplay(EglPlatformDeviceExt, device, 0);

    /// <inheritdoc />
    public bool Initialize(nint display) => EglInitialize(display, out _, out _) != 0;

    /// <inheritdoc />
    public bool BindGlesApi() => EglBindApi(EglOpenGlEsApi) != 0;

    /// <inheritdoc />
    public bool ChooseConfig(nint display, out nint config, out int count) => EglChooseConfig(display, ConfigAttributes, out config, 1, out count) != 0;

    /// <inheritdoc />
    public nint CreateContext(nint display, nint config) => EglCreateContext(display, config, 0, ContextAttributes);

    /// <inheritdoc />
    public nint CreatePbuffer(nint display, nint config) => EglCreatePbuffer(display, config, PbufferAttributes);

    /// <inheritdoc />
    public nint CreateWindowSurface(nint display, nint config, nint window) => EglCreateWindowSurface(display, config, window, NoAttributes);

    /// <inheritdoc />
    public nint CreateTextureSurface(nint display, nint config, nint texture) => EglCreateTextureSurface(display, EglD3DTextureAngle, texture, config, NoAttributes);

    /// <inheritdoc />
    public bool MakeCurrent(nint display, nint surface, nint context)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return EglMakeCurrent(display, surface, surface, context) != 0;
    }

    /// <inheritdoc />
    public bool SwapBuffers(nint display, nint surface)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        ArgumentOutOfRangeException.ThrowIfZero(surface);
        return EglSwapBuffers(display, surface) != 0;
    }

    /// <inheritdoc />
    public bool DestroySurface(nint display, nint surface)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        ArgumentOutOfRangeException.ThrowIfZero(surface);
        return EglDestroySurface(display, surface) != 0;
    }

    /// <inheritdoc />
    public bool DestroyContext(nint display, nint context)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        ArgumentOutOfRangeException.ThrowIfZero(context);
        return EglDestroyContext(display, context) != 0;
    }

    /// <inheritdoc />
    public bool Terminate(nint display)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return EglTerminate(display) != 0;
    }

    /// <inheritdoc />
    public bool ReleaseDevice(nint device)
    {
        ArgumentOutOfRangeException.ThrowIfZero(device);
        return EglReleaseDevice(device) != 0;
    }

    /// <inheritdoc />
    public int GetError() => EglGetError();

    /// <inheritdoc />
    public nint GetProcAddress(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return EglGetProcAddress(name);
    }

    /// <inheritdoc />
    public nint CreateTextureImage(nint display, nint texture) => EglCreateImage(display, 0, EglD3D11TextureAngle, texture, NoAttributes);

    /// <inheritdoc />
    public bool DestroyImage(nint display, nint image)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        ArgumentOutOfRangeException.ThrowIfZero(image);
        return EglDestroyImage(display, image) != 0;
    }

    /// <inheritdoc />
    public uint BindImageTexture(nint image)
    {
        GlGenTextures(1, out uint name);
        GlBindTexture(GlTexture2D, name);
        GlTexParameter(GlTexture2D, GlTextureMinFilter, GlLinear);
        GlTexParameter(GlTexture2D, GlTextureMagFilter, GlLinear);
        GlBindImage(GlTexture2D, image);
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

    /// <summary>Gets ANGLE's entry points.</summary>
    /// <returns>The entry points, as their interface.</returns>
    internal static IAngle Create() => new Angle();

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
