// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>How a created texture is bound on the GPU, and whether another device may open it.</summary>
[Flags]
public enum GpuTextureUse
{
    /// <summary>No binding.</summary>
    None = 0,

    /// <summary>Drawn into (<c>D3D11_BIND_RENDER_TARGET</c>).</summary>
    RenderTarget = 1,

    /// <summary>Sampled (<c>D3D11_BIND_SHADER_RESOURCE</c>).</summary>
    ShaderResource = 2,

    /// <summary>
    /// Opened by another device on the same adapter through an NT handle (<c>D3D11_RESOURCE_MISC_SHARED_NTHANDLE</c> with
    /// <c>D3D11_RESOURCE_MISC_SHARED</c>); <see cref="IGpuTexture.CreateSharedHandle"/> makes the handle.
    /// </summary>
    Shared = 4,
}
