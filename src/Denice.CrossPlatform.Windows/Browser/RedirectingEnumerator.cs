// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;

// S3251: the virtual endpoint hooks are implemented only by the redirection proof build; normal builds use the real endpoints.
#pragma warning disable S3251

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The DENICE IMMDeviceEnumerator Chromium receives from libcef.dll's redirected CoCreateInstance. Enumeration and
/// notification registration go to the real enumerator; render devices from GetDefaultAudioEndpoint and GetDevice are
/// wrapped so their IAudioClient is DENICE's. Capture devices stay real.
/// </summary>
[GeneratedComClass]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio redirection: COM out pointers are unmanaged.")]
internal sealed unsafe partial class RedirectingEnumerator : IMMDeviceEnumerator
{
    private const int Render = 0;
    private readonly IMMDeviceEnumerator _real;
    private readonly TimeProvider _clock;

    /// <summary>Initializes a new instance of the <see cref="RedirectingEnumerator"/> class.</summary>
    /// <param name="real">The real enumerator.</param>
    /// <param name="clock">The injected clock.</param>
    internal RedirectingEnumerator(IMMDeviceEnumerator real, TimeProvider clock)
    {
        _real = real;
        _clock = clock;
    }

    /// <inheritdoc />
    public int EnumAudioEndpoints(int flow, uint stateMask, nint* devices)
    {
        int status = _real.EnumAudioEndpoints(flow, stateMask, devices);
        SupplyVirtualEndpoints(flow, stateMask, devices, ref status);
        return status;
    }

    /// <inheritdoc />
    public int GetDefaultAudioEndpoint(int flow, int role, nint* endpoint)
    {
        int status = _real.GetDefaultAudioEndpoint(flow, role, endpoint);
        RedirectionDiagnostics.Note($"IMMDeviceEnumerator.GetDefaultAudioEndpoint flow {flow} role {role} -> 0x{status:x8}");
        if (flow != Render)
        {
            return status;
        }

        bool supplied = false;
        SupplyVirtualDefault(endpoint, ref status, ref supplied);
        return status != ComNative.Ok || supplied ? status : WrapInPlace(endpoint);
    }

    /// <inheritdoc />
    public int GetDevice(nint id, nint* device)
    {
        string name = id == 0 ? string.Empty : new string((char*)id);
        RedirectionDiagnostics.Note("IMMDeviceEnumerator.GetDevice " + name);
        bool supplied = false;
        SupplyVirtualDevice(name, device, ref supplied);
        if (supplied)
        {
            return ComNative.Ok;
        }

        int status = _real.GetDevice(id, device);
        if (status != ComNative.Ok)
        {
            return status;
        }

        int* flow = stackalloc int[1];
        flow[0] = -1;
        nint endpoint = ComNative.QueryInterface(*device, typeof(IMMEndpoint).GUID);
        if (endpoint != 0)
        {
            _ = ComNative.Wrap<IMMEndpoint>(endpoint).GetDataFlow(flow);
            _ = ComNative.Release(endpoint);
        }

        return flow[0] == Render ? WrapInPlace(device) : status;
    }

    /// <inheritdoc />
    public int RegisterEndpointNotificationCallback(nint client) => _real.RegisterEndpointNotificationCallback(client);

    /// <inheritdoc />
    public int UnregisterEndpointNotificationCallback(nint client) => _real.UnregisterEndpointNotificationCallback(client);

    private int WrapInPlace(nint* device)
    {
        nint real = *device;
        nint* id = stackalloc nint[1];
        id[0] = 0;
        IMMDevice wrapped = ComNative.Wrap<IMMDevice>(real);
        _ = wrapped.GetId(id);
        string name = id[0] == 0 ? string.Empty : new string((char*)id[0]);
        *device = ComNative.Expose(new RedirectingDevice(wrapped, name, _clock), typeof(IMMDevice).GUID);
        _ = ComNative.Release(real);
        RedirectionDiagnostics.Count("render endpoints wrapped");
        return ComNative.Ok;
    }

    /// <summary>Proof build only: replaces an empty render endpoint collection with the one virtual endpoint.</summary>
    /// <param name="flow">The data flow asked for.</param>
    /// <param name="stateMask">The device states asked for.</param>
    /// <param name="devices">The collection returned.</param>
    /// <param name="status">The HRESULT returned.</param>
    partial void SupplyVirtualEndpoints(int flow, uint stateMask, nint* devices, ref int status);

    /// <summary>Proof build only: supplies the virtual endpoint when the system has no default render endpoint.</summary>
    /// <param name="endpoint">The endpoint returned.</param>
    /// <param name="status">The HRESULT returned.</param>
    /// <param name="supplied">Set when the virtual endpoint was supplied, which is not wrapped again.</param>
    partial void SupplyVirtualDefault(nint* endpoint, ref int status, ref bool supplied);

    /// <summary>Proof build only: returns the virtual endpoint for its own id.</summary>
    /// <param name="id">The endpoint id asked for.</param>
    /// <param name="device">The device returned.</param>
    /// <param name="supplied">Set when the virtual endpoint was supplied.</param>
    partial void SupplyVirtualDevice(string id, nint* device, ref bool supplied);
}
