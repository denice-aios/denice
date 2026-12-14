// Copyright (c) Denice.ai. All rights reserved.

using Vortice.Direct3D11;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// One reference to a shared Direct3D 11 fence on one device, with that device's immediate context (the plain half of
/// <see cref="IGpuSharedFence"/>). The device that created the fence and each device that opened it hold their own; the
/// holder keeps it in a field and releases it through <see cref="IGpuSharedFence.Release"/>.
/// </summary>
internal sealed class GpuSharedFenceState
{
    /// <summary>Initializes a new instance of the <see cref="GpuSharedFenceState"/> class.</summary>
    /// <param name="commands">The device's immediate context, borrowed for the fence's lifetime.</param>
    /// <param name="fence">The owned fence reference.</param>
    internal GpuSharedFenceState(ID3D11DeviceContext commands, ID3D11Fence fence)
    {
        Commands = commands;
        Fence = fence;
    }

    /// <summary>Gets the device's immediate context, borrowed for the fence's lifetime.</summary>
    internal ID3D11DeviceContext Commands { get; }

    /// <summary>Gets the owned fence reference.</summary>
    internal ID3D11Fence Fence { get; }
}
