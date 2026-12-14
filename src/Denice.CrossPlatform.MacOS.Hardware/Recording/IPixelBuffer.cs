// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

/// <summary>
/// The native steps on an encoder pixel buffer (<see cref="PixelBufferState"/>): a BGRA, Metal-compatible Core Video buffer
/// from the video writer's pool, backed by an IOSurface the GPU can render into.
/// </summary>
public interface IPixelBuffer
{
    /// <summary>Takes another owned reference to the same buffer.</summary>
    /// <param name="buffer">The buffer reference.</param>
    /// <returns>The new reference, released independently.</returns>
    PixelBufferState Retain(PixelBufferState buffer);

    /// <summary>Gets the IOSurface backing the buffer, borrowed for as long as the reference is held.</summary>
    /// <param name="buffer">The buffer reference.</param>
    /// <returns>The IOSurface.</returns>
    internal nint Surface(PixelBufferState buffer);

    /// <summary>Copies complete BGRA rows from CPU memory into the buffer.</summary>
    /// <param name="buffer">The buffer reference.</param>
    /// <param name="bgra">The first source row.</param>
    /// <param name="stride">The bytes between source rows; at least four bytes per pixel of the buffer's width.</param>
    internal void CopyFrom(PixelBufferState buffer, nint bgra, int stride);
}
