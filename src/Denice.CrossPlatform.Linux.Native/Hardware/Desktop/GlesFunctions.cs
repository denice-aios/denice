// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>
/// The Linux desktop's OpenGL ES functions as managed delegates. <see cref="EglGraphics"/>, the owner of libEGL and
/// libGLESv2, resolves each one through eglGetProcAddress after the display is initialized and converts it to its delegate
/// (approved: document-e613bd2d…, revision 4bd7edc0…: resolved through EGL, never by linking libGLESv2 by name). This
/// class only holds them: calling a delegate is ordinary managed code, with no unsafe code.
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
    /// <param name="flush">glFlush.</param>
    /// <param name="fenceSync">glFenceSync.</param>
    /// <param name="clientWaitSync">glClientWaitSync.</param>
    /// <param name="deleteSync">glDeleteSync.</param>
    /// <param name="genFramebuffers">glGenFramebuffers.</param>
    /// <param name="bindFramebuffer">glBindFramebuffer.</param>
    /// <param name="framebufferTexture">glFramebufferTexture2D.</param>
    /// <param name="checkFramebufferStatus">glCheckFramebufferStatus.</param>
    /// <param name="deleteFramebuffers">glDeleteFramebuffers.</param>
    /// <param name="clearColor">glClearColor.</param>
    /// <param name="clear">glClear.</param>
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
        TextureStorageFunction textureStorage,
        FlushFunction flush,
        FenceSyncFunction fenceSync,
        ClientWaitSyncFunction clientWaitSync,
        DeleteSyncFunction deleteSync,
        GenFramebuffersFunction genFramebuffers,
        BindFramebufferFunction bindFramebuffer,
        FramebufferTextureFunction framebufferTexture,
        CheckFramebufferStatusFunction checkFramebufferStatus,
        DeleteFramebuffersFunction deleteFramebuffers,
        ClearColorFunction clearColor,
        ClearFunction clear)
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
        Flush = flush;
        FenceSync = fenceSync;
        ClientWaitSync = clientWaitSync;
        DeleteSync = deleteSync;
        GenFramebuffers = genFramebuffers;
        BindFramebuffer = bindFramebuffer;
        FramebufferTexture = framebufferTexture;
        CheckFramebufferStatus = checkFramebufferStatus;
        DeleteFramebuffers = deleteFramebuffers;
        ClearColor = clearColor;
        Clear = clear;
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

    /// <summary>glFlush.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void FlushFunction();

    /// <summary>glFenceSync (OpenGL ES 3.0).</summary>
    /// <param name="condition">The condition, GL_SYNC_GPU_COMMANDS_COMPLETE.</param>
    /// <param name="flags">The flags, zero.</param>
    /// <returns>The sync object, or zero.</returns>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint FenceSyncFunction(uint condition, uint flags);

    /// <summary>glClientWaitSync (OpenGL ES 3.0).</summary>
    /// <param name="sync">The sync object.</param>
    /// <param name="flags">Zero or GL_SYNC_FLUSH_COMMANDS_BIT.</param>
    /// <param name="timeout">The timeout in nanoseconds; zero polls.</param>
    /// <returns>GL_ALREADY_SIGNALED, GL_TIMEOUT_EXPIRED, GL_CONDITION_SATISFIED or GL_WAIT_FAILED.</returns>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate uint ClientWaitSyncFunction(nint sync, uint flags, ulong timeout);

    /// <summary>glDeleteSync (OpenGL ES 3.0).</summary>
    /// <param name="sync">The sync object.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void DeleteSyncFunction(nint sync);

    /// <summary>glGenFramebuffers for one framebuffer.</summary>
    /// <param name="count">The framebuffer count, one.</param>
    /// <param name="framebuffer">The generated framebuffer.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void GenFramebuffersFunction(int count, out uint framebuffer);

    /// <summary>glBindFramebuffer.</summary>
    /// <param name="target">The target.</param>
    /// <param name="framebuffer">The framebuffer, zero for the default one.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void BindFramebufferFunction(uint target, uint framebuffer);

    /// <summary>glFramebufferTexture2D.</summary>
    /// <param name="target">The framebuffer target.</param>
    /// <param name="attachment">The attachment point.</param>
    /// <param name="textureTarget">The texture target.</param>
    /// <param name="texture">The texture.</param>
    /// <param name="level">The mipmap level.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void FramebufferTextureFunction(uint target, uint attachment, uint textureTarget, uint texture, int level);

    /// <summary>glCheckFramebufferStatus.</summary>
    /// <param name="target">The framebuffer target.</param>
    /// <returns>The completeness status.</returns>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate uint CheckFramebufferStatusFunction(uint target);

    /// <summary>glDeleteFramebuffers for one framebuffer.</summary>
    /// <param name="count">The framebuffer count, one.</param>
    /// <param name="framebuffer">The framebuffer.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void DeleteFramebuffersFunction(int count, in uint framebuffer);

    /// <summary>glClearColor.</summary>
    /// <param name="red">The red component, 0 to 1.</param>
    /// <param name="green">The green component, 0 to 1.</param>
    /// <param name="blue">The blue component, 0 to 1.</param>
    /// <param name="alpha">The alpha component, 0 to 1.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ClearColorFunction(float red, float green, float blue, float alpha);

    /// <summary>glClear.</summary>
    /// <param name="mask">The buffers to clear.</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ClearFunction(uint mask);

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

    /// <summary>Gets glFlush.</summary>
    internal FlushFunction Flush { get; }

    /// <summary>Gets glFenceSync.</summary>
    internal FenceSyncFunction FenceSync { get; }

    /// <summary>Gets glClientWaitSync.</summary>
    internal ClientWaitSyncFunction ClientWaitSync { get; }

    /// <summary>Gets glDeleteSync.</summary>
    internal DeleteSyncFunction DeleteSync { get; }

    /// <summary>Gets glGenFramebuffers.</summary>
    internal GenFramebuffersFunction GenFramebuffers { get; }

    /// <summary>Gets glBindFramebuffer.</summary>
    internal BindFramebufferFunction BindFramebuffer { get; }

    /// <summary>Gets glFramebufferTexture2D.</summary>
    internal FramebufferTextureFunction FramebufferTexture { get; }

    /// <summary>Gets glCheckFramebufferStatus.</summary>
    internal CheckFramebufferStatusFunction CheckFramebufferStatus { get; }

    /// <summary>Gets glDeleteFramebuffers.</summary>
    internal DeleteFramebuffersFunction DeleteFramebuffers { get; }

    /// <summary>Gets glClearColor.</summary>
    internal ClearColorFunction ClearColor { get; }

    /// <summary>Gets glClear.</summary>
    internal ClearFunction Clear { get; }
}
