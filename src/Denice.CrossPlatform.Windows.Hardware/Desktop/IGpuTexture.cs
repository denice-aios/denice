// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The steps on one owned reference to a Direct3D 11 texture on the compositor's device. It is the behaviour half of a
/// texture: the reference is a <see cref="GpuTextureState"/> its owner holds, and releasing it releases that reference only.
/// Only the device and adapters of this assembly accept a texture back.
/// </summary>
internal interface IGpuTexture
{
    /// <summary>Gets the texture's layout.</summary>
    /// <param name="texture">The texture.</param>
    /// <returns>The layout.</returns>
    GpuTextureLayout Layout(GpuTextureState texture);

    /// <summary>Gets the native <c>ID3D11Texture2D</c> pointer, borrowed for as long as the reference is held (ANGLE imports it).</summary>
    /// <param name="texture">The texture.</param>
    /// <returns>The pointer.</returns>
    nint NativePointer(GpuTextureState texture);

    /// <summary>Releases the reference.</summary>
    /// <param name="texture">The texture.</param>
    void Release(GpuTextureState texture);
}
