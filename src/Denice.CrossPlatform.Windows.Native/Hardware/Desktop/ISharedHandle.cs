// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// Closes the NT handles <see cref="IGpuTexture.CreateSharedHandle"/> and <see cref="IGpuSharedFence.CreateSharedHandle"/>
/// make (<see cref="SharedHandle"/>).
/// </summary>
internal interface ISharedHandle
{
    /// <summary>Closes an owned NT handle; the objects already opened through it stay valid.</summary>
    /// <param name="handle">The handle, invalid after the call.</param>
    void Close(nint handle);
}
