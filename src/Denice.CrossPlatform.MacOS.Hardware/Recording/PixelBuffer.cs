// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// The owned <see cref="IPixelBuffer"/> adapter: one retained <c>CVPixelBuffer</c> reference. It is <c>internal</c> with a
/// <c>private</c> constructor and handed out only as its interface, by the video writer that allocates the buffers. It is
/// the native owner of the Core Video pixel-buffer access family (its <c>LibraryImport</c> declarations are its own private
/// members); its reference counting goes through <see cref="ICoreFoundation"/> and its row copies through
/// <see cref="INativeMemory"/>.
/// </summary>
internal sealed partial class PixelBuffer : IPixelBuffer
{
    private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";

    private static readonly ICoreFoundation CoreFoundationOwner = CoreFoundation.Shared;
    private static readonly INativeMemory Memory = NativeMemoryCopier.Shared;
    private readonly int _width;
    private readonly int _height;

    // Private constructor (Wall 1): only the writer's pool and Retain construct it.
    private PixelBuffer(RetainedObject handle, int width, int height)
    {
        Handle = handle;
        _width = width;
        _height = height;
    }

    /// <inheritdoc />
    public nint Surface => CVPixelBufferGetIOSurface(Handle);

    /// <summary>Gets the retained Core Video reference, for the writer that appends it.</summary>
    internal RetainedObject Handle { get; }

    /// <inheritdoc />
    public void CopyFrom(nint bgra, int stride)
    {
        int result = CVPixelBufferLockBaseAddress(Handle, 0);
        if (result != 0)
        {
            throw new IOException($"Cannot lock recording pixel buffer: {result}.");
        }

        try
        {
            nint target = CVPixelBufferGetBaseAddress(Handle);
            int targetStride = checked((int)CVPixelBufferGetBytesPerRow(Handle));
            Memory.CopyRows(target, targetStride, bgra, stride, _width * 4, _height);
        }
        finally
        {
            _ = CVPixelBufferUnlockBaseAddress(Handle, 0);
        }
    }

    /// <inheritdoc />
    public IPixelBuffer Retain() => new PixelBuffer(CoreFoundationOwner.Retain(Handle), _width, _height);

    /// <inheritdoc />
    public void Dispose() => Handle.Dispose();

    /// <summary>Takes ownership of a buffer the pool just created.</summary>
    /// <param name="buffer">The owned Core Video buffer.</param>
    /// <param name="width">The buffer's pixel width.</param>
    /// <param name="height">The buffer's pixel height.</param>
    /// <returns>The buffer, as its interface.</returns>
    internal static IPixelBuffer Own(nint buffer, int width, int height) => new PixelBuffer(CoreFoundationOwner.Own(buffer), width, height);

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CVPixelBufferGetIOSurface(RetainedObject buffer);

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int CVPixelBufferLockBaseAddress(RetainedObject buffer, nuint flags);

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int CVPixelBufferUnlockBaseAddress(RetainedObject buffer, nuint flags);

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CVPixelBufferGetBaseAddress(RetainedObject buffer);

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nuint CVPixelBufferGetBytesPerRow(RetainedObject buffer);
}
