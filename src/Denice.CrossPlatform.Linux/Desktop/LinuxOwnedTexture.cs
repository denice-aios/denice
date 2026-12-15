// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native.Hardware.Desktop;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// Owns a compositor texture on the window's draw context, wrapped for Skia drawing. A recording copies it on a CUDA stream
/// whose unmap orders the next GL drawing after the copy, so it needs no consumer count; it is deleted only after the
/// GPU work on it completes. It reaches GLES and Skia only through <see cref="IEglGraphics"/> and <see cref="GpuTexture"/>.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "The compositor releases GL resources on the creating context thread after consumers complete.")]
internal sealed class LinuxOwnedTexture : IDisposable
{
    private readonly LinuxGpuContext _graphics;
    private GpuTexture? _texture;

    private LinuxOwnedTexture(LinuxGpuContext graphics)
    {
        _graphics = graphics;
    }

    /// <summary>Gets the pixel width.</summary>
    internal int Width { get; private set; }

    /// <summary>Gets the pixel height.</summary>
    internal int Height { get; private set; }

    /// <summary>Gets the owned GLES texture name, zero once disposed.</summary>
    internal uint Texture => _texture?.Name ?? 0;

    /// <summary>Gets the Skia render surface.</summary>
    internal SKSurface Surface => _texture?.Surface ?? throw new ObjectDisposedException(nameof(LinuxOwnedTexture));

    /// <inheritdoc />
    public void Dispose()
    {
        if (_texture is not { Name: not 0 } texture)
        {
            // Nothing was generated: there is no GL work to complete.
            if (_texture is not null)
            {
                ServiceLookup.Get<IEglGraphics>().DeleteOwnedTexture(_texture);
            }

            _texture = null;
            return;
        }

        IEglGraphics egl = _graphics.Egl;
        egl.FlushSkiaAndWait();
        egl.Finish();
        egl.DeleteOwnedTexture(texture);
        _texture = null;
        egl.ResetSkia();
    }

    /// <summary>Allocates a texture without CPU pixel storage.</summary>
    /// <param name="graphics">The creating graphics context.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The owned texture.</returns>
    internal static LinuxOwnedTexture Create(LinuxGpuContext graphics, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var texture = new LinuxOwnedTexture(graphics);
        try
        {
            texture.Initialize(width, height);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    private void Initialize(int width, int height)
    {
        Width = width;
        Height = height;
        IEglGraphics egl = _graphics.Egl;
        _texture = egl.CreateTexture(width, height);
        uint error = egl.GlError();
        if (_texture.Name == 0 || error != 0)
        {
            throw new InvalidOperationException("GLES could not allocate the owned composition texture.");
        }

        egl.ResetSkia();
        if (!egl.WrapOwnedTexture(_texture))
        {
            throw new InvalidOperationException("Skia could not wrap the owned composition texture.");
        }
    }
}
