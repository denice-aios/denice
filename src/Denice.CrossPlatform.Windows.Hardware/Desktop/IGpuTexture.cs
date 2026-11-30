// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// One owned reference to a Direct3D 11 texture on the compositor's device. Disposing releases this reference only. Only
/// the device and adapters of this assembly accept it back.
/// </summary>
internal interface IGpuTexture : IDisposable
{
    /// <summary>Gets the texture's layout.</summary>
    GpuTextureLayout Layout { get; }

    /// <summary>Gets the native <c>ID3D11Texture2D</c> pointer, borrowed for as long as this reference is held (ANGLE imports it).</summary>
    nint NativePointer { get; }
}
