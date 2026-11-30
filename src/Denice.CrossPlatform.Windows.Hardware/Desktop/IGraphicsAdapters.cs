// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The system's DXGI adapters, in DXGI's order, and the Direct3D 11 device created on one of them. The compositor decides
/// which adapter is acceptable (never a software rasterizer) and how a refusal reads; this is the only way it reaches DXGI
/// enumeration or <c>D3D11CreateDevice</c>, so that decision runs against a fake on any machine.
/// </summary>
internal interface IGraphicsAdapters : IDisposable
{
    /// <summary>Describes the adapter at an index.</summary>
    /// <param name="index">The zero-based adapter index.</param>
    /// <param name="adapter">The adapter's description, when one exists at the index.</param>
    /// <returns><see langword="false"/> once the index is past the last adapter.</returns>
    bool TryDescribe(uint index, out DisplayAdapter adapter);

    /// <summary>Creates a BGRA- and video-capable Direct3D 11 device (feature level 11.1 or 11.0) on the adapter at an index.</summary>
    /// <param name="index">The zero-based adapter index.</param>
    /// <param name="device">The device, owned by the caller, or <see langword="null"/> when creation failed.</param>
    /// <returns>The <c>D3D11CreateDevice</c> HRESULT.</returns>
    int CreateDevice(uint index, out IGpuDevice? device);
}
