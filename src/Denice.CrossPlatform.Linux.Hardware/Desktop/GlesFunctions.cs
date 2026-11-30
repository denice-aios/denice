// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Hardware.Desktop;

/// <summary>
/// The Linux desktop's OpenGL ES functions as managed delegates. <see cref="EglGraphics"/>, the owner of libEGL and
/// libGLESv2, resolves each one through eglGetProcAddress after the display is initialized and converts it to its delegate
/// (approved: document-e613bd2d…, revision 4bd7edc0…: resolved through EGL, never by linking libGLESv2 by name). This
/// class only holds them: calling a delegate is ordinary managed code, so <see cref="GpuTexture"/> can use them without
/// being a native owner and without unsafe code.
/// </summary>
internal sealed class GlesFunctions
{
    /// <summary>Initializes a new instance of the <see cref="GlesFunctions"/> class.</summary>
    /// <param name="getString">glGetString.</param>
    /// <param name="getError">glGetError.</param>
    /// <param name="genTextures">glGenTextures.</param>
    /// <param name="deleteTextures">glDeleteTextures.</param>
    /// <param name="bindTexture">glBindTexture.</param>
    /// <param name="texParameter">glTexParameteri.</param>
    /// <param name="finish">glFinish.</param>
    /// <param name="getInteger">glGetIntegerv.</param>
    /// <param name="getStringAt">glGetStringi.</param>
    /// <param name="textureStorage">glTexStorage2D.</param>
    internal GlesFunctions(
        GetStringFunction getString,
        GetErrorFunction getError,
        GenTexturesFunction genTextures,
        DeleteTexturesFunction deleteTextures,
        BindTextureFunction bindTexture,
        TexParameterFunction texParameter,
        FinishFunction finish,
        GetIntegerFunction getInteger,
        GetStringAtFunction getStringAt,
        TextureStorageFunction textureStorage)
    {
        GetString = getString;
        GetError = getError;
        GenTextures = genTextures;
        DeleteTextures = deleteTextures;
        BindTexture = bindTexture;
        TexParameter = texParameter;
        Finish = finish;
        GetInteger = getInteger;
        GetStringAt = getStringAt;
        TextureStorage = textureStorage;
    }

    /// <summary>glGetString.</summary>
    /// <param name="name">The string name.</param>
    /// <returns>The borrowed string pointer.</returns>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint GetStringFunction(uint name);

    /// <summary>glGetError.</summary>
    /// <returns>The error, zero for none.</returns>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate uint GetErrorFunction();

    /// <summary>glGenTextures for one texture.</summary>
    /// <param name="count">The texture count, one.</param>
    /// <param name="texture">The generated texture.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void GenTexturesFunction(int count, out uint texture);

    /// <summary>glDeleteTextures for one texture.</summary>
    /// <param name="count">The texture count, one.</param>
    /// <param name="texture">The texture.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void DeleteTexturesFunction(int count, in uint texture);

    /// <summary>glBindTexture.</summary>
    /// <param name="target">The target.</param>
    /// <param name="texture">The texture.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void BindTextureFunction(uint target, uint texture);

    /// <summary>glTexParameteri.</summary>
    /// <param name="target">The target.</param>
    /// <param name="name">The parameter.</param>
    /// <param name="value">The value.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void TexParameterFunction(uint target, uint name, int value);

    /// <summary>glFinish.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void FinishFunction();

    /// <summary>glGetIntegerv for one value.</summary>
    /// <param name="name">The parameter.</param>
    /// <param name="value">The value.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void GetIntegerFunction(uint name, out int value);

    /// <summary>glGetStringi (OpenGL ES 3.0).</summary>
    /// <param name="name">The string type.</param>
    /// <param name="index">The element index.</param>
    /// <returns>The borrowed string pointer.</returns>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint GetStringAtFunction(uint name, uint index);

    /// <summary>glTexStorage2D (OpenGL ES 3.0).</summary>
    /// <param name="target">The target.</param>
    /// <param name="levels">The mipmap level count.</param>
    /// <param name="format">The sized internal format.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void TextureStorageFunction(uint target, int levels, uint format, int width, int height);

    /// <summary>Gets glGetString.</summary>
    internal GetStringFunction GetString { get; }

    /// <summary>Gets glGetError.</summary>
    internal GetErrorFunction GetError { get; }

    /// <summary>Gets glGenTextures.</summary>
    internal GenTexturesFunction GenTextures { get; }

    /// <summary>Gets glDeleteTextures.</summary>
    internal DeleteTexturesFunction DeleteTextures { get; }

    /// <summary>Gets glBindTexture.</summary>
    internal BindTextureFunction BindTexture { get; }

    /// <summary>Gets glTexParameteri.</summary>
    internal TexParameterFunction TexParameter { get; }

    /// <summary>Gets glFinish.</summary>
    internal FinishFunction Finish { get; }

    /// <summary>Gets glGetIntegerv.</summary>
    internal GetIntegerFunction GetInteger { get; }

    /// <summary>Gets glGetStringi.</summary>
    internal GetStringAtFunction GetStringAt { get; }

    /// <summary>Gets glTexStorage2D.</summary>
    internal TextureStorageFunction TextureStorage { get; }
}
