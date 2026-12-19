// Copyright (c) Denice.ai. All rights reserved.

using Vortice.Direct3D11;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// One hardware Direct3D 11 device (the plain half of <see cref="IGpuDevice"/>): the owned <c>ID3D11Device</c> reference
/// and its immediate context. Its holder keeps it in a field and hands it to <see cref="IGpuDevice"/> for every step; only
/// this assembly reads the native objects.
/// </summary>
internal sealed class GpuDeviceState
{
    /// <summary>Initializes a new instance of the <see cref="GpuDeviceState"/> class.</summary>
    /// <param name="device">The owned device reference.</param>
    /// <param name="commands">The device's immediate context, released with the device.</param>
    internal GpuDeviceState(ID3D11Device device, ID3D11DeviceContext commands)
    {
        Device = device;
        Commands = commands;
    }

    /// <summary>Gets the owned device reference.</summary>
    internal ID3D11Device Device { get; }

    /// <summary>Gets the device's immediate context, released with the device.</summary>
    internal ID3D11DeviceContext Commands { get; }
}
