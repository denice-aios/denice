// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>The texture pixel formats the compositor, the browser import and the encoder use.</summary>
public enum GpuFormat
{
    /// <summary>Any other DXGI format; never accepted from the browser and never created.</summary>
    Other,

    /// <summary><c>DXGI_FORMAT_R8G8B8A8_UNORM</c>.</summary>
    Rgba8,

    /// <summary><c>DXGI_FORMAT_B8G8R8A8_UNORM</c>.</summary>
    Bgra8,

    /// <summary><c>DXGI_FORMAT_NV12</c>, the H.264 encoder's input.</summary>
    Nv12,
}
