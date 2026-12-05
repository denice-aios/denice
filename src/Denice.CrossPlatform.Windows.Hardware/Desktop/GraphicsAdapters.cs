// Copyright (c) Denice.ai. All rights reserved.

using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGraphicsAdapters"/> adapter: the single owner of the DXGI factory and of
/// <c>D3D11CreateDevice</c>. It holds no state; each enumeration's factory is the caller's <see cref="GraphicsAdaptersState"/>.
/// It is made only in this assembly's <see cref="Registration.Register"/> and handed out only as its interface.
/// </summary>
internal sealed class GraphicsAdapters : IGraphicsAdapters
{
    /// <summary>Initializes a new instance of the <see cref="GraphicsAdapters"/> class.</summary>
    internal GraphicsAdapters()
    {
    }

    /// <inheritdoc />
    public GraphicsAdaptersState Open() => new(DXGI.CreateDXGIFactory1<IDXGIFactory1>());

    /// <inheritdoc />
    public bool TryDescribe(GraphicsAdaptersState adapters, uint index, out DisplayAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        IDXGIAdapter1? found = null;
        try
        {
            if (!adapters.Factory.EnumAdapters1(index, out found).Success || found is null)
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
    public int CreateDevice(GraphicsAdaptersState adapters, uint index, out GpuDeviceState? device)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        device = null;
        IDXGIAdapter1? adapter = null;
        try
        {
            Result enumerated = adapters.Factory.EnumAdapters1(index, out adapter);
            if (!enumerated.Success || adapter is null)
            {
                return enumerated.Code;
            }

            Result created = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out ID3D11Device? native);
            if (created.Success && native is not null)
            {
                // Vortice caches the immediate context wrapper on the device; the device's release disposes it once.
                device = new GpuDeviceState(native, native.ImmediateContext);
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
    public void Close(GraphicsAdaptersState adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        adapters.Factory.Dispose();
    }
}
