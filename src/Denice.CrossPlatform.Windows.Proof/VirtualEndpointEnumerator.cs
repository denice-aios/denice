// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// The proof's audio endpoint source: the system's enumerator, plus one virtual render endpoint
/// (<see cref="VirtualDevice"/>) wherever the system has none (hosted runners) — in the render enumeration, as the default
/// render endpoint, and by its id. The redirecting enumerator wraps what this returns, as it wraps real endpoints.
/// </summary>
/// <param name="real">The system's enumerator.</param>
/// <param name="sink">The redirection's sink, which the virtual endpoint's clients report to.</param>
internal sealed class VirtualEndpointEnumerator(IMMDeviceEnumerator real, ICefAudioSink sink) : IMMDeviceEnumerator
{
    /// <summary>The virtual endpoint's id.</summary>
    internal const string VirtualId = "{0.0.0.00000000}.{denice-virtual-render-endpoint}";

    private const int Render = 0;
    private const int All = 2;
    private const uint Active = 1;

    /// <inheritdoc />
    public int EnumAudioEndpoints(int flow, uint stateMask, out nint devices)
    {
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        int status = real.EnumAudioEndpoints(flow, stateMask, out devices);
        uint count = 0;
        if (status == ComNative.Ok && devices != 0)
        {
            _ = com.Wrap<IMMDeviceCollection>(devices).GetCount(out count);
        }

        ServiceLookup.Get<IAudioTrace>().Note($"IMMDeviceEnumerator.EnumAudioEndpoints flow {flow} mask 0x{stateMask:x} -> 0x{status:x8}, {count} real endpoints");
        if (flow is Render or All && count == 0 && (stateMask & Active) != 0)
        {
            _ = com.Release(devices);
            devices = com.Expose(new VirtualCollection(sink), typeof(IMMDeviceCollection).GUID);
            ServiceLookup.Get<IAudioTrace>().Count("virtual endpoint supplied in EnumAudioEndpoints");
            status = ComNative.Ok;
        }

        return status;
    }

    /// <inheritdoc />
    public int GetDefaultAudioEndpoint(int flow, int role, out nint endpoint)
    {
        int status = real.GetDefaultAudioEndpoint(flow, role, out endpoint);
        if (flow != Render || status != ComNative.NotFound)
        {
            return status;
        }

        ServiceLookup.Get<IAudioTrace>().Count("virtual endpoint supplied as default");
        endpoint = Virtual(sink);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetDevice(nint id, out nint device)
    {
        if (string.Equals(ServiceLookup.Get<IComRuntime>().ReadString(id), VirtualId, StringComparison.Ordinal))
        {
            device = Virtual(sink);
            return ComNative.Ok;
        }

        return real.GetDevice(id, out device);
    }

    /// <inheritdoc />
    public int RegisterEndpointNotificationCallback(nint client) => real.RegisterEndpointNotificationCallback(client);

    /// <inheritdoc />
    public int UnregisterEndpointNotificationCallback(nint client) => real.UnregisterEndpointNotificationCallback(client);

    /// <summary>Creates the virtual endpoint, with one reference for the caller.</summary>
    /// <param name="sink">The redirection's sink, which the endpoint's clients report to.</param>
    /// <returns>Its IMMDevice.</returns>
    internal static nint Virtual(ICefAudioSink sink) => ServiceLookup.Get<IComRuntime>().Expose(new VirtualDevice(sink), typeof(IMMDevice).GUID);
}
