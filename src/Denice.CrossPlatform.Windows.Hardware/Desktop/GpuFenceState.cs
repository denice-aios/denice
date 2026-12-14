// Copyright (c) Denice.ai. All rights reserved.

using Vortice.Direct3D11;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// One <c>D3D11_QUERY_EVENT</c> on a device's immediate context (the plain half of <see cref="IGpuFence"/>). Its holder
/// keeps it in a field and releases it through <see cref="IGpuFence.Release"/>.
/// </summary>
internal sealed class GpuFenceState
{
    /// <summary>Initializes a new instance of the <see cref="GpuFenceState"/> class.</summary>
    /// <param name="commands">The device's immediate context, borrowed for the fence's lifetime.</param>
    /// <param name="query">The owned event query.</param>
    internal GpuFenceState(ID3D11DeviceContext commands, ID3D11Query query)
    {
        Commands = commands;
        Query = query;
    }

    /// <summary>Gets the device's immediate context, borrowed for the fence's lifetime.</summary>
    internal ID3D11DeviceContext Commands { get; }

    /// <summary>Gets the owned event query.</summary>
    internal ID3D11Query Query { get; }
}
