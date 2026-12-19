// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>Runs the watcher's action when the default console render endpoint changes; every other notification is ignored.</summary>
/// <param name="changed">The watcher's action.</param>
[GeneratedComClass]
internal sealed partial class DefaultDeviceNotifications(Action changed) : IMMNotificationClient
{
    private const int Render = 0;
    private const int Console = 0;

    /// <inheritdoc />
    public int OnDeviceStateChanged(nint deviceId, uint state) => ComNative.Ok;

    /// <inheritdoc />
    public int OnDeviceAdded(nint deviceId) => ComNative.Ok;

    /// <inheritdoc />
    public int OnDeviceRemoved(nint deviceId) => ComNative.Ok;

    /// <inheritdoc />
    public int OnDefaultDeviceChanged(int flow, int role, nint deviceId)
    {
        if (flow == Render && role == Console)
        {
            changed();
        }

        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int OnPropertyValueChanged(nint deviceId, nint key) => ComNative.Ok;
}
