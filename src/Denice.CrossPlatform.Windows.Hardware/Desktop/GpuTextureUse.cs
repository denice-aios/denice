// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>How a created texture is bound on the GPU.</summary>
[Flags]
internal enum GpuTextureUse
{
    /// <summary>No binding.</summary>
    None = 0,

    /// <summary>Drawn into (<c>D3D11_BIND_RENDER_TARGET</c>).</summary>
    RenderTarget = 1,

    /// <summary>Sampled (<c>D3D11_BIND_SHADER_RESOURCE</c>).</summary>
    ShaderResource = 2,
}
