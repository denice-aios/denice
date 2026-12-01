// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuTexture"/> adapter: one GLES texture with immutable RGBA8 storage, its Skia backend texture
/// and render surface. It calls GLES only through the <see cref="GlesFunctions"/> its owner (<see cref="EglGraphics"/>)
/// resolved, so it makes no native call of its own. It is <c>internal</c> with a <c>private</c> constructor and handed
/// out only as its interface.
/// </summary>
internal sealed class GpuTexture : IGpuTexture
{
    private const uint Texture2D = 0x0DE1;
    private const uint Rgba8 = 0x8058;
    private readonly GlesFunctions _gles;
    private readonly GRContext _skia;
    private readonly int _width;
    private readonly int _height;
    private GRBackendTexture? _backend;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private GpuTexture(GlesFunctions gles, GRContext skia, uint name, int width, int height)
    {
        _gles = gles;
        _skia = skia;
        Name = name;
        _width = width;
        _height = height;
    }

    /// <inheritdoc />
    public uint Name { get; private set; }

    /// <inheritdoc />
    public SKSurface? Surface { get; private set; }

    /// <inheritdoc />
    public bool Wrap()
    {
        _backend = new GRBackendTexture(_width, _height, false, new GRGlTextureInfo(Texture2D, Name, Rgba8));
        SKSurface surface = SKSurface.Create(_skia, _backend, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888);
        if (surface.Handle == 0)
        {
            surface.Dispose();
            return false;
        }

        Surface = surface;
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Surface?.Dispose();
        _backend?.Dispose();
        Surface = null;
        _backend = null;
        if (Name != 0)
        {
            uint name = Name;
            _gles.DeleteTextures(1, in name);
            Name = 0;
        }
    }

    /// <summary>Generates one texture with linear filtering and edge clamping, bound to GL_TEXTURE_2D.</summary>
    /// <param name="gles">The resolved GLES functions.</param>
    /// <returns>The texture name, zero when GLES generated none.</returns>
    internal static uint Generate(GlesFunctions gles)
    {
        gles.GenTextures(1, out uint texture);
        gles.BindTexture(Texture2D, texture);
        gles.TexParameter(Texture2D, 0x2801, 0x2601);
        gles.TexParameter(Texture2D, 0x2800, 0x2601);
        gles.TexParameter(Texture2D, 0x2802, 0x812F);
        gles.TexParameter(Texture2D, 0x2803, 0x812F);
        return texture;
    }

    /// <summary>Allocates a texture with immutable RGBA8 storage and no CPU pixel storage.</summary>
    /// <param name="gles">The resolved GLES functions.</param>
    /// <param name="skia">The Skia context the surface is created on.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The texture, as its interface.</returns>
    internal static IGpuTexture Allocate(GlesFunctions gles, GRContext skia, int width, int height)
    {
        uint name = Generate(gles);
        gles.TextureStorage(Texture2D, 1, Rgba8, width, height);
        return new GpuTexture(gles, skia, name, width, height);
    }
}
