// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Hardware.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>One fake Core Video buffer with a reference count; each reference is its own <see cref="IPixelBuffer"/>.</summary>
internal sealed class FakePixelBuffer
{
    private FakePixelBuffer(int id) => Surface = id * 0x100;

    /// <summary>Gets the buffer's fake IOSurface.</summary>
    internal nint Surface { get; }

    /// <summary>Gets the references still held.</summary>
    internal int References { get; private set; }

    /// <summary>Gets the CPU copies made into the buffer.</summary>
    internal int Copies { get; private set; }

    /// <summary>Creates a buffer with no references yet.</summary>
    /// <param name="id">The buffer's identity.</param>
    /// <returns>The buffer.</returns>
    internal static FakePixelBuffer Create(int id) => new(id);

    /// <summary>Takes a reference.</summary>
    /// <returns>The reference.</returns>
    internal IPixelBuffer Reference()
    {
        References++;
        return new Handle(this);
    }

    private sealed class Handle(FakePixelBuffer buffer) : IPixelBuffer
    {
        private bool _released;

        public nint Surface => buffer.Surface;

        public void CopyFrom(nint bgra, int stride) => buffer.Copies++;

        public IPixelBuffer Retain() => buffer.Reference();

        public void Dispose()
        {
            if (!_released)
            {
                _released = true;
                buffer.References--;
            }
        }
    }
}
