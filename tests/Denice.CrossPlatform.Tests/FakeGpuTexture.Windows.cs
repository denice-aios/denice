// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A texture with no GPU memory: a layout, a unique fake native pointer, and whether it was released. Its GPU
/// (<see cref="FakeGraphicsAdapters"/>) makes it and answers the texture service for its <see cref="State"/>.
/// </summary>
internal sealed class FakeGpuTexture
{
    /// <summary>Initializes a new instance of the <see cref="FakeGpuTexture"/> class.</summary>
    /// <param name="layout">The layout it reports.</param>
    /// <param name="pointer">Its fake native pointer.</param>
    internal FakeGpuTexture(GpuTextureLayout layout, nint pointer)
    {
        Layout = layout;
        NativePointer = pointer;
    }

    /// <summary>Gets the state the texture service hands out for this texture.</summary>
    internal Handle State { get; } = new Direct3DTexture(new GpuTextureState(null!));

    /// <summary>Gets the layout it reports.</summary>
    internal GpuTextureLayout Layout { get; }

    /// <summary>Gets its fake native pointer.</summary>
    internal nint NativePointer { get; }

    /// <summary>Gets a value indicating whether the texture was released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Releases the texture.</summary>
    internal void Release() => IsDisposed = true;
}
