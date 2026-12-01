// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;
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
    private static readonly IComRuntime Com = ComNative.Com;
    private readonly IMMDeviceEnumerator _real;
    private readonly TimeProvider _clock;

    /// <summary>Initializes a new instance of the <see cref="RedirectingEnumerator"/> class.</summary>
    /// <param name="real">The endpoint source's enumerator.</param>
    /// <param name="clock">The injected clock.</param>
    internal RedirectingEnumerator(IMMDeviceEnumerator real, TimeProvider clock)
    {
        _real = real;
        _clock = clock;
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
        AudioTrace.Note($"IMMDeviceEnumerator.GetDevice {Com.ReadString(id)}");
        int status = _real.GetDevice(id, out device);
        if (status != ComNative.Ok)
        {
            return status;
        }

        int flow = -1;
        nint endpoint = Com.QueryInterface(device, typeof(IMMEndpoint).GUID);
        if (endpoint != 0)
        {
            _ = Com.Wrap<IMMEndpoint>(endpoint).GetDataFlow(out flow);
            _ = Com.Release(endpoint);
        }

        return flow == Render ? WrapInPlace(ref device) : status;
    }

    /// <inheritdoc />
    public int RegisterEndpointNotificationCallback(nint client) => _real.RegisterEndpointNotificationCallback(client);

    /// <inheritdoc />
    public int UnregisterEndpointNotificationCallback(nint client) => _real.UnregisterEndpointNotificationCallback(client);

    private int WrapInPlace(ref nint device)
    {
        IMMDevice wrapped = ComNative.Take<IMMDevice>(device);
        _ = wrapped.GetId(out nint id);
        string name = Com.ReadString(id);
        Com.FreeTaskMemory(id);
        device = Com.Expose(new RedirectingDevice(wrapped, name, _clock), typeof(IMMDevice).GUID);
        AudioTrace.Count("render endpoints wrapped");
        return ComNative.Ok;
    }
}
