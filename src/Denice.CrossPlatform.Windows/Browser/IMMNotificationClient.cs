// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>IMMNotificationClient (mmdeviceapi.h), in vtable order: the endpoint changes the mixer output follows.</summary>
[GeneratedComInterface]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio output: the COM signature takes unmanaged pointers.")]
[Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
internal partial interface IMMNotificationClient
{
    /// <summary>OnDeviceStateChanged.</summary>
    /// <param name="deviceId">The endpoint id.</param>
    /// <param name="state">The new DEVICE_STATE.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int OnDeviceStateChanged(nint deviceId, uint state);

    /// <summary>OnDeviceAdded.</summary>
    /// <param name="deviceId">The endpoint id.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int OnDeviceAdded(nint deviceId);

    /// <summary>OnDeviceRemoved.</summary>
    /// <param name="deviceId">The endpoint id.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int OnDeviceRemoved(nint deviceId);

    /// <summary>OnDefaultDeviceChanged.</summary>
    /// <param name="flow">The EDataFlow.</param>
    /// <param name="role">The ERole.</param>
    /// <param name="deviceId">The new default endpoint id, or null when there is none.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int OnDefaultDeviceChanged(int flow, int role, nint deviceId);

    /// <summary>OnPropertyValueChanged.</summary>
    /// <param name="deviceId">The endpoint id.</param>
    /// <param name="key">
    /// The PROPERTYKEY. It is a 20-byte structure passed by value, which both the x64 and the arm64 calling conventions pass
    /// as a pointer to a copy, so it is declared as that pointer.
    /// </param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int OnPropertyValueChanged(nint deviceId, nint key);
}
