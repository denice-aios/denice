// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// A wrapped render endpoint: Activate(IAudioClient) returns a DENICE <see cref="WasapiRedirectedClient"/>, so whatever
/// endpoint the page asks for plays through the mixer (the approved central policy); everything else goes to the real
/// device.
/// </summary>
[GeneratedComClass]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio redirection: COM out pointers are unmanaged.")]
internal sealed unsafe partial class RedirectingDevice : IMMDevice, IMMEndpoint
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
    public int Activate(Guid* iid, uint context, nint parameters, nint* instance)
    {
        if (TryActivateClient(iid, _id, _clock, instance))
        {
            return ComNative.Ok;
        }

        RedirectionDiagnostics.Note($"IMMDevice.Activate {*iid} on {_id} -> real device");
        return _real.Activate(iid, context, parameters, instance);
    }

    /// <inheritdoc />
    public int OpenPropertyStore(uint access, nint* store) => _real.OpenPropertyStore(access, store);

    /// <inheritdoc />
    public int GetId(nint* id)
    {
        *id = ComNative.TaskString(_id);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetState(uint* state) => _real.GetState(state);

    /// <inheritdoc />
    public int GetDataFlow(int* flow)
    {
        // Only render endpoints are wrapped.
        *flow = 0;
        return ComNative.Ok;
    }

    /// <summary>Activates a DENICE client when the IAudioClient interface is asked for.</summary>
    /// <param name="iid">The interface asked for.</param>
    /// <param name="id">The endpoint id.</param>
    /// <param name="clock">The injected clock.</param>
    /// <param name="instance">Receives the client.</param>
    /// <returns>Whether a DENICE client was returned.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The client's lifetime belongs to Chromium's COM reference; it stays registered (silent once stopped) until the process exits.")]
    internal static bool TryActivateClient(Guid* iid, string id, TimeProvider clock, nint* instance)
    {
        Guid asked = *iid;
        RedirectionDiagnostics.Count("IMMDevice.Activate " + asked);
        if (asked != typeof(IAudioClient).GUID)
        {
            return false;
        }

        RedirectionDiagnostics.Count("DENICE IAudioClient activations");
        RedirectionDiagnostics.Note("IMMDevice.Activate IAudioClient on " + id + " -> DENICE client");
        *instance = ComNative.Expose(new WasapiRedirectedClient(clock, id), asked);
        return true;
    }
}
