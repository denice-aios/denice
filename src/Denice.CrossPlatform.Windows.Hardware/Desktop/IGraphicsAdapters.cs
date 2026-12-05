// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The system's DXGI adapters, in DXGI's order, and the Direct3D 11 device created on one of them. The compositor decides
/// which adapter is acceptable (never a software rasterizer) and how a refusal reads; this is the only way it reaches DXGI
/// enumeration or <c>D3D11CreateDevice</c>, so that decision runs against a fake on any machine. It is the behaviour half of
/// an enumeration: the enumeration's state is a <see cref="GraphicsAdaptersState"/> the caller holds.
/// </summary>
internal interface IGraphicsAdapters
{
    /// <summary>Opens the system's DXGI factory for one enumeration.</summary>
    /// <returns>The enumeration, closed by <see cref="Close"/>.</returns>
    GraphicsAdaptersState Open();

    /// <summary>Describes the adapter at an index.</summary>
    /// <param name="adapters">The enumeration.</param>
    /// <param name="index">The zero-based adapter index.</param>
    /// <param name="adapter">The adapter's description, when one exists at the index.</param>
    /// <returns><see langword="false"/> once the index is past the last adapter.</returns>
    bool TryDescribe(GraphicsAdaptersState adapters, uint index, out DisplayAdapter adapter);

    /// <summary>Creates a BGRA- and video-capable Direct3D 11 device (feature level 11.1 or 11.0) on the adapter at an index.</summary>
    /// <param name="adapters">The enumeration.</param>
    /// <param name="index">The zero-based adapter index.</param>
    /// <param name="device">The device, owned by the caller, or <see langword="null"/> when creation failed.</param>
    /// <returns>The <c>D3D11CreateDevice</c> HRESULT.</returns>
    int CreateDevice(GraphicsAdaptersState adapters, uint index, out GpuDeviceState? device);

    /// <summary>
    /// Creates a device like <see cref="CreateDevice"/> on the adapter with a locally unique identifier
    /// (<c>IDXGIFactory4::EnumAdapterByLuid</c>), so a second device runs on exactly the adapter of a first one.
    /// </summary>
    /// <param name="adapters">The enumeration.</param>
    /// <param name="luid">The adapter's <see cref="DisplayAdapter.Luid"/>.</param>
    /// <param name="device">The device, owned by the caller, or <see langword="null"/> when no adapter has the identifier or creation failed.</param>
    /// <returns>The <c>EnumAdapterByLuid</c> HRESULT when it failed, otherwise the <c>D3D11CreateDevice</c> HRESULT.</returns>
    int CreateDeviceByLuid(GraphicsAdaptersState adapters, long luid, out GpuDeviceState? device);

    /// <summary>Releases the enumeration's DXGI factory.</summary>
    /// <param name="adapters">The enumeration.</param>
    void Close(GraphicsAdaptersState adapters);
}
