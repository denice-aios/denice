// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

/// <summary>
/// One owned reference to an encoder pixel buffer, as plain state: a BGRA, Metal-compatible Core Video buffer from the
/// video writer's pool, backed by an IOSurface the GPU can render into, and its size. <see cref="IPixelBuffer"/> does every
/// native step on it. Disposing releases this reference only; the buffer lives on while another reference (from
/// <see cref="IPixelBuffer.Retain"/>) or the encoder still holds it.
/// </summary>
internal sealed class PixelBufferState : IDisposable
{
    /// <summary>Initializes a new instance of the <see cref="PixelBufferState"/> class.</summary>
    /// <param name="handle">The owned Core Video reference.</param>
    /// <param name="width">The buffer's pixel width.</param>
    /// <param name="height">The buffer's pixel height.</param>
    internal PixelBufferState(RetainedObject handle, int width, int height)
    {
        Handle = handle;
        Width = width;
        Height = height;
    }

    /// <summary>Gets the retained Core Video reference.</summary>
    internal RetainedObject Handle { get; }

    /// <summary>Gets the buffer's pixel width.</summary>
    internal int Width { get; }

    /// <summary>Gets the buffer's pixel height.</summary>
    internal int Height { get; }

    /// <inheritdoc />
    public void Dispose() => Handle.Dispose();
}
