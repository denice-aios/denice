// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// The owned <see cref="IPixelBuffer"/> adapter: one retained <c>CVPixelBuffer</c> reference. It is <c>internal</c> with a
/// <c>private</c> constructor and handed out only as its interface, by the video writer that allocates the buffers.
/// </summary>
internal sealed class PixelBuffer : IPixelBuffer
{
    private readonly int _width;
    private readonly int _height;

    // Private constructor (Wall 1): only the writer's pool and Retain construct it.
    private PixelBuffer(RetainedHandle handle, int width, int height)
    {
        Handle = handle;
        _width = width;
        _height = height;
    }

    /// <inheritdoc />
    public nint Surface => VideoNative.CVPixelBufferGetIOSurface(Handle);

    /// <summary>Gets the retained Core Video reference, for the writer that appends it.</summary>
    internal RetainedHandle Handle { get; }

    /// <inheritdoc />
    public void CopyFrom(nint bgra, int stride)
    {
        int result = VideoNative.CVPixelBufferLockBaseAddress(Handle, 0);
        if (result != 0)
        {
            throw new IOException($"Cannot lock recording pixel buffer: {result}.");
        }

        try
        {
            nint target = VideoNative.CVPixelBufferGetBaseAddress(Handle);
            int targetStride = checked((int)VideoNative.CVPixelBufferGetBytesPerRow(Handle));
            for (int row = 0; row < _height; row++)
            {
                _ = VideoNative.CopyMemory(target + (row * targetStride), bgra + (row * stride), (nuint)(_width * 4));
            }
        }
        finally
        {
            _ = VideoNative.CVPixelBufferUnlockBaseAddress(Handle, 0);
        }
    }

    /// <inheritdoc />
    public IPixelBuffer Retain() => new PixelBuffer(RetainedHandle.Own(VideoNative.CFRetain(Handle), coreFoundation: true), _width, _height);

    /// <inheritdoc />
    public void Dispose() => Handle.Dispose();

    /// <summary>Takes ownership of a buffer the pool just created.</summary>
    /// <param name="buffer">The owned Core Video buffer.</param>
    /// <param name="width">The buffer's pixel width.</param>
    /// <param name="height">The buffer's pixel height.</param>
    /// <returns>The buffer, as its interface.</returns>
    internal static IPixelBuffer Own(nint buffer, int width, int height) => new PixelBuffer(RetainedHandle.Own(buffer, coreFoundation: true), width, height);
}
