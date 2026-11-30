// Copyright (c) Denice.ai. All rights reserved.

using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGraphicsAdapters"/> adapter: the single owner of the DXGI factory and of
/// <c>D3D11CreateDevice</c>. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class GraphicsAdapters : IGraphicsAdapters
{
    private readonly IDXGIFactory1 _factory;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private GraphicsAdapters()
    {
        _factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
    }

    /// <inheritdoc />
    public bool TryDescribe(uint index, out DisplayAdapter adapter)
    {
        IDXGIAdapter1? found = null;
        try
        {
            if (!_factory.EnumAdapters1(index, out found).Success || found is null)
            {
                adapter = default;
                return false;
            }

            AdapterDescription1 description = found.Description1;
            adapter = new DisplayAdapter(description.Description, description.VendorId, description.DeviceId, (description.Flags & AdapterFlags.Software) == AdapterFlags.Software);
            return true;
        }
        finally
        {
            found?.Dispose();
        }
    }

    /// <inheritdoc />
    public int CreateDevice(uint index, out IGpuDevice? device)
    {
        device = null;
        IDXGIAdapter1? adapter = null;
        try
        {
            Result enumerated = _factory.EnumAdapters1(index, out adapter);
            if (!enumerated.Success || adapter is null)
            {
                return enumerated.Code;
            }

            Result created = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out ID3D11Device? native);
            if (created.Success && native is not null)
            {
                device = GpuDevice.Own(native);
            }
            else
            {
                native?.Dispose();
            }

            return created.Code;
        }
        finally
        {
            adapter?.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _factory.Dispose();

    /// <summary>Opens the system's DXGI factory.</summary>
    /// <returns>The adapters, as their interface.</returns>
    internal static IGraphicsAdapters Create() => new GraphicsAdapters();
}
