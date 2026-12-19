// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// The recorder's reused NV12 textures, one per sample slot of the sink writer (frame-ownership design: "the encoder's 8
/// sample slots become a pool of 8 reused NV12 textures"). They are made at the recording size on the compositor's device,
/// and made again only when a recording starts at another size or on another device; the encoder decides which slot is
/// free. Every Direct3D call goes through <see cref="IGpuDevice"/> and <see cref="IGpuTexture"/>, fetched where used.
/// </summary>
internal sealed class Nv12Pool : IDisposable
{
    private readonly Handle?[] _textures;
    private Handle? _device;
    private uint _width;
    private uint _height;

    /// <summary>Initializes a new instance of the <see cref="Nv12Pool"/> class, with no textures yet.</summary>
    /// <param name="capacity">The number of slots.</param>
    internal Nv12Pool(int capacity)
    {
        _textures = new Handle?[capacity];
    }

    /// <summary>Releases every texture; the next <see cref="Ensure"/> makes them again.</summary>
    public void Dispose()
    {
        for (int slot = 0; slot < _textures.Length; slot++)
        {
            if (_textures[slot] is { } texture)
            {
                ServiceLookup.Get<IGpuTexture>().Release(texture);
                _textures[slot] = null;
            }
        }

        _device = null;
    }

    /// <summary>Gets one slot's texture, made by <see cref="Ensure"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The slot's NV12 texture.</returns>
    internal Handle Texture(int slot) => _textures[slot] ?? throw new InvalidOperationException("The NV12 pool has no textures yet.");

    /// <summary>
    /// Makes every slot's texture at a size on a device, unless the pool already holds textures of that size on that
    /// device; textures of another size or device are released first.
    /// </summary>
    /// <param name="device">The compositor's device, borrowed.</param>
    /// <param name="width">The even recording width.</param>
    /// <param name="height">The even recording height.</param>
    internal void Ensure(Handle device, uint width, uint height)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (ReferenceEquals(_device, device) && _width == width && _height == height)
        {
            return;
        }

        Dispose();
        IGpuDevice devices = ServiceLookup.Get<IGpuDevice>();
        for (int slot = 0; slot < _textures.Length; slot++)
        {
            _textures[slot] = devices.CreateTexture(device, width, height, GpuFormat.Nv12, GpuTextureUse.RenderTarget);
        }

        _device = device;
        _width = width;
        _height = height;
    }
}
