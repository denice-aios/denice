// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// Closes the NT handles <see cref="IGpuTexture.CreateSharedHandle"/> and <see cref="IGpuSharedFence.CreateSharedHandle"/>
/// make. The runtime's owning handle wrapper closes it (<c>CloseHandle</c>), so this assembly declares no kernel32 import.
/// </summary>
internal static class SharedHandle
{
    /// <summary>Closes an owned NT handle; the objects already opened through it stay valid.</summary>
    /// <param name="handle">The handle, invalid after the call.</param>
    internal static void Close(nint handle)
    {
        using var owned = new SafeWaitHandle(handle, ownsHandle: true);
    }
}
