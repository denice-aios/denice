// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// One owned reference to an encoder pixel buffer: a BGRA, Metal-compatible Core Video buffer from the video writer's
/// pool, backed by an IOSurface the GPU can render into. Disposing releases this reference only; the buffer lives on while
/// another reference (from <see cref="Retain"/>) or the encoder still holds it.
/// </summary>
internal interface IPixelBuffer : IDisposable
{
    /// <summary>Gets the IOSurface backing the buffer, borrowed for as long as this reference is held.</summary>
    nint Surface { get; }

    /// <summary>Copies complete BGRA rows from CPU memory into the buffer.</summary>
    /// <param name="bgra">The first source row.</param>
    /// <param name="stride">The bytes between source rows; at least four bytes per pixel of the buffer's width.</param>
    void CopyFrom(nint bgra, int stride);

    /// <summary>Takes another owned reference to the same buffer.</summary>
    /// <returns>The new reference, released independently.</returns>
    IPixelBuffer Retain();
}
