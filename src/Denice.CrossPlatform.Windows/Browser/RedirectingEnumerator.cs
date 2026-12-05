// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The DENICE IMMDeviceEnumerator Chromium receives from libcef.dll's redirected CoCreateInstance. Enumeration and
/// notification registration go to the endpoint source (the real enumerator in production); render devices from
/// GetDefaultAudioEndpoint and GetDevice are wrapped so their IAudioClient is DENICE's. Capture devices stay real.
/// </summary>
[GeneratedComClass]
internal sealed partial class RedirectingEnumerator : IMMDeviceEnumerator
{
    private const int Render = 0;
    private readonly IMMDeviceEnumerator _real;

    /// <summary>Initializes a new instance of the <see cref="RedirectingEnumerator"/> class.</summary>
    /// <param name="real">The endpoint source's enumerator.</param>
    internal RedirectingEnumerator(IMMDeviceEnumerator real)
    {
        _real = real;
    }

    /// <inheritdoc />
    public int EnumAudioEndpoints(int flow, uint stateMask, out nint devices) => _real.EnumAudioEndpoints(flow, stateMask, out devices);

    /// <inheritdoc />
    public int GetDefaultAudioEndpoint(int flow, int role, out nint endpoint)
    {
        int status = _real.GetDefaultAudioEndpoint(flow, role, out endpoint);
        AudioTrace.Note($"IMMDeviceEnumerator.GetDefaultAudioEndpoint flow {flow} role {role} -> 0x{status:x8}");
        return flow != Render || status != ComNative.Ok ? status : WrapInPlace(ref endpoint);
    }

    /// <inheritdoc />
    public int GetDevice(nint id, out nint device)
    {
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        AudioTrace.Note($"IMMDeviceEnumerator.GetDevice {com.ReadString(id)}");
        int status = _real.GetDevice(id, out device);
        if (status != ComNative.Ok)
        {
            return status;
        }

        int flow = -1;
        nint endpoint = com.QueryInterface(device, typeof(IMMEndpoint).GUID);
        if (endpoint != 0)
        {
            _ = com.Wrap<IMMEndpoint>(endpoint).GetDataFlow(out flow);
            _ = com.Release(endpoint);
        }

        return flow == Render ? WrapInPlace(ref device) : status;
    }

    /// <inheritdoc />
    public int RegisterEndpointNotificationCallback(nint client) => _real.RegisterEndpointNotificationCallback(client);

    /// <inheritdoc />
    public int UnregisterEndpointNotificationCallback(nint client) => _real.UnregisterEndpointNotificationCallback(client);

    private static int WrapInPlace(ref nint device)
    {
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        IMMDevice wrapped = ComNative.Take<IMMDevice>(device);
        _ = wrapped.GetId(out nint id);
        string name = com.ReadString(id);
        com.FreeTaskMemory(id);
        device = com.Expose(new RedirectingDevice(wrapped, name), typeof(IMMDevice).GUID);
        AudioTrace.Count("render endpoints wrapped");
        return ComNative.Ok;
    }
}
