// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.CompilerServices;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// One pool buffer with no Core Video behind it: a fake IOSurface address, the references taken to it and the copies
/// made into it. Each reference is a <see cref="PixelBufferState"/> over an empty handle, released when disposed; the
/// registered pixel buffer service (<see cref="NewService"/>) finds the buffer behind any reference.
/// </summary>
internal sealed class FakePixelBuffer
{
    private static readonly ConditionalWeakTable<PixelBufferState, FakePixelBuffer> Owners = new();
    private readonly List<PixelBufferState> _references = [];

    private FakePixelBuffer(int id) => Surface = id * 0x100;

    /// <summary>Gets the buffer's fake IOSurface.</summary>
    internal nint Surface { get; }

    /// <summary>Gets the references taken to the buffer and not yet released.</summary>
    internal int References => _references.Count(reference => !reference.Handle.IsClosed);

    /// <summary>Gets the CPU copies made into the buffer.</summary>
    internal int Copies { get; private set; }

    /// <summary>Creates a buffer.</summary>
    /// <param name="id">Its number, which gives its surface.</param>
    /// <returns>The buffer.</returns>
    internal static FakePixelBuffer Create(int id) => new(id);

    /// <summary>Creates the pixel buffer service over every fake buffer, which the tests that use the buffers register.</summary>
    /// <returns>The service.</returns>
    internal static IPixelBuffer NewService() => new Buffers();

    /// <summary>Takes a reference to the buffer, as the pool's buffer or a retain gives one.</summary>
    /// <returns>The reference, released when disposed.</returns>
    internal PixelBufferState Reference()
    {
        var reference = new PixelBufferState(RetainedObject.Own(0, RetainedObject.Release.CoreFoundation), 0, 0);
        Owners.Add(reference, this);
        _references.Add(reference);
        return reference;
    }

    /// <summary>The pixel buffer service over the fake buffers.</summary>
    private sealed class Buffers : IPixelBuffer
    {
        public nint Surface(PixelBufferState buffer) => Of(buffer).Surface;

        public void CopyFrom(PixelBufferState buffer, nint bgra, int stride) => Of(buffer).Copies++;

        public PixelBufferState Retain(PixelBufferState buffer) => Of(buffer).Reference();

        private static FakePixelBuffer Of(PixelBufferState reference) =>
            Owners.TryGetValue(reference, out FakePixelBuffer? buffer) ? buffer : throw new InvalidOperationException("The pixel buffer is not a fake one.");
    }
}
