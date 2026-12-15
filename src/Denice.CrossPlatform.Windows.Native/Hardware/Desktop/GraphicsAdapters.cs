// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGraphicsAdapters"/> adapter: the single owner of the DXGI factory and of
/// <c>D3D11CreateDevice</c>. It holds no state; each enumeration's factory is the caller's <see cref="GraphicsAdaptersState"/> (a <see cref="AdapterEnumeration"/> handle).
/// It is made only in this assembly's <see cref="Registration.Register"/> and handed out only as its interface.
/// </summary>
internal sealed class GraphicsAdapters : IGraphicsAdapters
{
    /// <summary>Initializes a new instance of the <see cref="GraphicsAdapters"/> class.</summary>
    internal GraphicsAdapters()
    {
    }

    /// <inheritdoc />
    public Handle Open() => new AdapterEnumeration(new GraphicsAdaptersState(DXGI.CreateDXGIFactory1<IDXGIFactory1>()));

    /// <inheritdoc />
    public bool TryDescribe(Handle adapters, uint index, out DisplayAdapter adapter)
    {
        GraphicsAdaptersState state = OwnHandles.State<GraphicsAdaptersState>(adapters);
        IDXGIAdapter1? found = null;
        try
        {
            if (!state.Factory.EnumAdapters1(index, out found).Success || found is null)
            {
                adapter = default;
                return false;
            }

            adapter = Describe(found.Description1);
            return true;
        }
        finally
        {
            found?.Dispose();
        }
    }

    /// <inheritdoc />
    public int CreateDevice(Handle adapters, uint index, out Handle? device)
    {
        GraphicsAdaptersState state = OwnHandles.State<GraphicsAdaptersState>(adapters);
        device = null;
        IDXGIAdapter1? adapter = null;
        try
        {
            Result enumerated = state.Factory.EnumAdapters1(index, out adapter);
            return enumerated.Success && adapter is not null ? CreateOn(adapter, out device) : enumerated.Code;
        }
        finally
        {
            adapter?.Dispose();
        }
    }

    /// <inheritdoc />
    public int CreateDeviceByLuid(Handle adapters, long luid, out Handle? device)
    {
        GraphicsAdaptersState state = OwnHandles.State<GraphicsAdaptersState>(adapters);
        device = null;
        IDXGIAdapter1? adapter = null;
        try
        {
            using var factory = state.Factory.QueryInterface<IDXGIFactory4>();
            Result found = factory.EnumAdapterByLuid(Luid.FromInt64(luid), out adapter);
            return found.Success && adapter is not null ? CreateOn(adapter, out device) : found.Code;
        }
        finally
        {
            adapter?.Dispose();
        }
    }

    /// <inheritdoc />
    public void Close(Handle adapters)
    {
        GraphicsAdaptersState state = OwnHandles.State<GraphicsAdaptersState>(adapters);
        state.Factory.Dispose();
    }

    /// <summary>Maps an adapter's DXGI description to the adapter as callers see it.</summary>
    /// <param name="description">The DXGI description.</param>
    /// <returns>The adapter.</returns>
    internal static DisplayAdapter Describe(AdapterDescription1 description) =>
        new(description.Description, description.VendorId, description.DeviceId, (description.Flags & AdapterFlags.Software) == AdapterFlags.Software, description.Luid);

    private static int CreateOn(IDXGIAdapter1 adapter, out Handle? device)
    {
        device = null;
        Result created = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out ID3D11Device? native);
        if (created.Success && native is not null)
        {
            // Vortice caches the immediate context wrapper on the device; the device's release disposes it once.
            device = new Direct3DDevice(new GpuDeviceState(native, native.ImmediateContext));
        }
        else
        {
            native?.Dispose();
        }

        return created.Code;
    }
}
