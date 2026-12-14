// Copyright (c) Denice.ai. All rights reserved.

using Vortice.Direct3D11;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// One owned reference to a Direct3D 11 texture on one of the hardware devices (the plain half of <see cref="IGpuTexture"/>).
/// Its holder keeps it in a field and releases it through <see cref="IGpuTexture.Release"/>; only this assembly reads the
/// native texture.
/// </summary>
internal sealed class GpuTextureState
{
    /// <summary>Initializes a new instance of the <see cref="GpuTextureState"/> class.</summary>
    /// <param name="texture">The owned texture reference.</param>
    internal GpuTextureState(ID3D11Texture2D texture)
    {
        Texture = texture;
    }

    /// <summary>Gets the owned texture reference.</summary>
    internal ID3D11Texture2D Texture { get; }
}
