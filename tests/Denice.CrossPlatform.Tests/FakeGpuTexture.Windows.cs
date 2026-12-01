// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;

namespace Denice.CrossPlatform.Tests;

/// <summary>A texture with no GPU memory: a layout, a unique fake native pointer, and whether it was released.</summary>
internal sealed class FakeGpuTexture : IGpuTexture
{
    private static long _nextPointer = 0x10_0000;

    /// <summary>Initializes a new instance of the <see cref="FakeGpuTexture"/> class.</summary>
    /// <param name="layout">The layout it reports.</param>
    internal FakeGpuTexture(GpuTextureLayout layout)
    {
        Layout = layout;
        NativePointer = (nint)Interlocked.Add(ref _nextPointer, 0x100);
    }

    /// <inheritdoc />
    public GpuTextureLayout Layout { get; }

    /// <inheritdoc />
    public nint NativePointer { get; }

    /// <summary>Gets a value indicating whether the texture was released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public void Dispose() => IsDisposed = true;

    /// <summary>Creates a single-level, single-sample texture.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="format">The pixel format.</param>
    /// <returns>The texture.</returns>
    internal static FakeGpuTexture Create(uint width, uint height, GpuFormat format) => new(new GpuTextureLayout(width, height, format, 1, 1, 1));
}
