// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Hardware.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>An owned texture with no GPU: a CPU raster surface stands in for the wrapped texture.</summary>
internal sealed class FakeGpuTexture : IGpuTexture
{
    private readonly FakeEglGraphics _graphics;
    private readonly int _width;
    private readonly int _height;

    /// <summary>Initializes a new instance of the <see cref="FakeGpuTexture"/> class.</summary>
    /// <param name="graphics">The fake GPU that records the steps.</param>
    /// <param name="name">The texture name.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    internal FakeGpuTexture(FakeEglGraphics graphics, uint name, int width, int height)
    {
        _graphics = graphics;
        Name = name;
        _width = width;
        _height = height;
    }

    /// <inheritdoc />
    public uint Name { get; }

    /// <inheritdoc />
    public SKSurface? Surface { get; private set; }

    /// <summary>Gets a value indicating whether the texture was deleted.</summary>
    internal bool Deleted { get; private set; }

    /// <inheritdoc />
    public bool Wrap()
    {
        if (!_graphics.Step("WrapOwnedTexture"))
        {
            return false;
        }

        Surface = SKSurface.Create(new SKImageInfo(_width, _height, SKColorType.Rgba8888, SKAlphaType.Premul));
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _graphics.Calls.Add("DeleteOwnedTexture");
        Surface?.Dispose();
        Surface = null;
        Deleted = true;
    }
}
