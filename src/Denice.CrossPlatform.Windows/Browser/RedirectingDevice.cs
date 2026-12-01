// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// A wrapped render endpoint: Activate(IAudioClient) returns a DENICE <see cref="WasapiRedirectedClient"/>, so whatever
/// endpoint the page asks for plays through the mixer (the approved central policy); everything else goes to the real
/// device.
/// </summary>
[GeneratedComClass]
internal sealed partial class RedirectingDevice : IMMDevice, IMMEndpoint
{
    private readonly IMMDevice _real;
    private readonly string _id;
    private readonly TimeProvider _clock;

    /// <summary>Initializes a new instance of the <see cref="RedirectingDevice"/> class.</summary>
    /// <param name="real">The real device.</param>
    /// <param name="id">The endpoint id.</param>
    /// <param name="clock">The injected clock.</param>
    internal RedirectingDevice(IMMDevice real, string id, TimeProvider clock)
    {
        _real = real;
        _id = id;
        _clock = clock;
    }

    /// <inheritdoc />
    public int Activate(in Guid iid, uint context, nint parameters, out nint instance)
    {
        if (TryActivateClient(iid, _id, _clock, out instance))
        {
            return ComNative.Ok;
        }

        AudioTrace.Note($"IMMDevice.Activate {iid} on {_id} -> real device");
        return _real.Activate(iid, context, parameters, out instance);
    }

    /// <inheritdoc />
    public int OpenPropertyStore(uint access, out nint store) => _real.OpenPropertyStore(access, out store);

    /// <inheritdoc />
    public int GetId(out nint id)
    {
        id = ComNative.TaskString(_id);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetState(out uint state) => _real.GetState(out state);

    /// <inheritdoc />
    public int GetDataFlow(out int flow)
    {
        // Only render endpoints are wrapped.
        flow = 0;
        return ComNative.Ok;
    }

    /// <summary>Activates a DENICE client when the IAudioClient interface is asked for.</summary>
    /// <param name="iid">The interface asked for.</param>
    /// <param name="id">The endpoint id.</param>
    /// <param name="clock">The injected clock.</param>
    /// <param name="instance">Receives the client.</param>
    /// <returns>Whether a DENICE client was returned.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The client's lifetime belongs to Chromium's COM reference; it stays registered (silent once stopped) until the process exits.")]
    internal static bool TryActivateClient(in Guid iid, string id, TimeProvider clock, out nint instance)
    {
        Guid asked = iid;
        instance = 0;
        AudioTrace.Count($"IMMDevice.Activate {asked}");
        if (asked != typeof(IAudioClient).GUID)
        {
            return false;
        }

        AudioTrace.Count("DENICE IAudioClient activations");
        AudioTrace.Note($"IMMDevice.Activate IAudioClient on {id} -> DENICE client");
        instance = ComNative.Com.Expose(new WasapiRedirectedClient(clock, id), asked);
        return true;
    }
}
