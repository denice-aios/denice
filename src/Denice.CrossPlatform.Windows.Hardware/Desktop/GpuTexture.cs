// Copyright (c) Denice.ai. All rights reserved.

using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuTexture"/> adapter over <c>ID3D11Texture2D</c> references, and the single owner of the mapping
/// between <see cref="GpuFormat"/> and DXGI formats. It holds no state; each reference is the caller's
/// <see cref="GpuTextureState"/>. It is made only in this assembly's <see cref="Registration.Register"/> and handed out only
/// as its interface.
/// </summary>
internal sealed class GpuTexture : IGpuTexture
{
    /// <summary>Initializes a new instance of the <see cref="GpuTexture"/> class.</summary>
    internal GpuTexture()
    {
    }

    /// <inheritdoc />
    public GpuTextureLayout Layout(GpuTextureState texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        Texture2DDescription description = texture.Texture.Description;
        return new GpuTextureLayout(description.Width, description.Height, FromDxgi(description.Format), description.ArraySize, description.MipLevels, description.SampleDescription.Count);
    }

    /// <inheritdoc />
    public nint NativePointer(GpuTextureState texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return texture.Texture.NativePointer;
    }

    /// <inheritdoc />
    public nint CreateSharedHandle(GpuTextureState texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        using var resource = texture.Texture.QueryInterface<IDXGIResource1>();
        return resource.CreateSharedHandle(null, Vortice.DXGI.SharedResourceFlags.Read | Vortice.DXGI.SharedResourceFlags.Write, null);
    }

    /// <inheritdoc />
    public void CloseSharedHandle(nint handle) => SharedHandle.Close(handle);

    /// <inheritdoc />
    public void Release(GpuTextureState texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        texture.Texture.Dispose();
    }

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
