// Copyright (c) Denice.ai. All rights reserved.

using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuTexture"/> adapter over one <c>ID3D11Texture2D</c> reference, and the single owner of the
/// mapping between <see cref="GpuFormat"/> and DXGI formats. It is <c>internal</c> with a <c>private</c> constructor and
/// handed out only as its interface.
/// </summary>
internal sealed class GpuTexture : IGpuTexture
{
    private readonly ID3D11Texture2D _texture;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private GpuTexture(ID3D11Texture2D texture)
    {
        _texture = texture;
    }

    /// <inheritdoc />
    public GpuTextureLayout Layout
    {
        get
        {
            Texture2DDescription description = _texture.Description;
            return new GpuTextureLayout(description.Width, description.Height, FromDxgi(description.Format), description.ArraySize, description.MipLevels, description.SampleDescription.Count);
        }
    }

    /// <inheritdoc />
    public nint NativePointer => _texture.NativePointer;

    /// <inheritdoc />
    public void Dispose() => _texture.Dispose();

    /// <summary>Takes ownership of a texture reference.</summary>
    /// <param name="texture">The reference, released when the returned texture is disposed.</param>
    /// <returns>The texture, as its interface.</returns>
    internal static IGpuTexture Own(ID3D11Texture2D texture) => new GpuTexture(texture);

    /// <summary>Gets the native texture behind a texture this assembly created.</summary>
    /// <param name="texture">The texture.</param>
    /// <returns>The borrowed native texture.</returns>
    /// <exception cref="ArgumentException">The texture did not come from this assembly.</exception>
    internal static ID3D11Texture2D Native(IGpuTexture texture) =>
        texture is GpuTexture owned ? owned._texture : throw new ArgumentException("The texture is not a Direct3D 11 texture of this device.", nameof(texture));

    /// <summary>Maps a format to its DXGI format.</summary>
    /// <param name="format">The format.</param>
    /// <returns>The DXGI format; <see cref="Format.Unknown"/> for <see cref="GpuFormat.Other"/>.</returns>
    internal static Format ToDxgi(GpuFormat format) => format switch
    {
        GpuFormat.Rgba8 => Format.R8G8B8A8_UNorm,
        GpuFormat.Bgra8 => Format.B8G8R8A8_UNorm,
        GpuFormat.Nv12 => Format.NV12,
        _ => Format.Unknown,
    };

    private static GpuFormat FromDxgi(Format format) => format switch
    {
        Format.R8G8B8A8_UNorm => GpuFormat.Rgba8,
        Format.B8G8R8A8_UNorm => GpuFormat.Bgra8,
        Format.NV12 => GpuFormat.Nv12,
        _ => GpuFormat.Other,
    };
}
