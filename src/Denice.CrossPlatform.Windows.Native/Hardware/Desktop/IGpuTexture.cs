// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The steps on one owned reference to a Direct3D 11 texture on one of the hardware devices. It is the behaviour half of a
/// texture: the reference is a <see cref="Direct3DTexture"/> handle its owner holds, and releasing it releases that reference only.
/// Only the device and adapters of this assembly accept a texture back.
/// </summary>
public interface IGpuTexture
{
    /// <summary>Gets the texture's layout.</summary>
    /// <param name="texture">The texture.</param>
    /// <returns>The layout.</returns>
    GpuTextureLayout Layout(Handle texture);

    /// <summary>Gets the native <c>ID3D11Texture2D</c> pointer, borrowed for as long as the reference is held (ANGLE imports it).</summary>
    /// <param name="texture">The texture.</param>
    /// <returns>The pointer, a <see cref="Direct3DTexturePointer"/> handle.</returns>
    Handle NativePointer(Handle texture);

    /// <summary>Releases the reference.</summary>
    /// <param name="texture">The texture.</param>
    void Release(Handle texture);

    /// <summary>
    /// Creates an NT handle another device opens the texture through (<c>IDXGIResource1::CreateSharedHandle</c>, read and
    /// write access); the texture must have been created <see cref="GpuTextureUse.Shared"/>.
    /// </summary>
    /// <param name="texture">The texture.</param>
    /// <returns>The handle, a <see cref="TextureShare"/> owned by the caller and closed by <see cref="CloseSharedHandle"/>.</returns>
    Handle CreateSharedHandle(Handle texture);

    /// <summary>Closes a handle <see cref="CreateSharedHandle"/> made; references already opened through it stay valid.</summary>
    /// <param name="handle">The handle, a <see cref="TextureShare"/>.</param>
    void CloseSharedHandle(Handle handle);
}
