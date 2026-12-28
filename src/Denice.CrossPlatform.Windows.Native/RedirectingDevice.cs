// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// A wrapped render endpoint: Activate(IAudioClient) returns a DENICE <see cref="RedirectedAudioClient"/> over a client the
/// sink makes, so whatever endpoint the page asks for plays through the mixer (the approved central policy); everything
/// else goes to the real device.
/// </summary>
[GeneratedComClass]
internal sealed partial class RedirectingDevice : IMMDevice, IMMEndpoint
{
    private readonly IMMDevice _real;
    private readonly string _id;
    private readonly ICefAudioSink _sink;

    /// <summary>Initializes a new instance of the <see cref="RedirectingDevice"/> class.</summary>
    /// <param name="real">The real device.</param>
    /// <param name="id">The endpoint id.</param>
    /// <param name="sink">The redirection's sink, which every redirected client reports to.</param>
    internal RedirectingDevice(IMMDevice real, string id, ICefAudioSink sink)
    {
        _real = real;
        _id = id;
        _sink = sink;
    }

    /// <inheritdoc />
    public int Activate(in Guid iid, uint context, nint parameters, out nint instance)
    {
        if (TryActivateClient(iid, _id, _sink, out instance))
        {
            return ComNative.Ok;
        }

        if (_sink.IsTracing)
        {
            _sink.Note(string.Create(CultureInfo.InvariantCulture, $"IMMDevice.Activate {iid} on {_id} -> real device"));
        }

        return _real.Activate(iid, context, parameters, out instance);
    }

    /// <inheritdoc />
    public int OpenPropertyStore(uint access, out nint store) => _real.OpenPropertyStore(access, out store);

    /// <inheritdoc />
    public int GetId(out nint id)
    {
        id = ServiceLookup.Get<IComShapes>().TaskString(_id);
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
    /// <param name="sink">The redirection's sink, which makes the client's mixer side.</param>
    /// <param name="instance">Receives the client.</param>
    /// <returns>Whether a DENICE client was returned.</returns>
    internal static bool TryActivateClient(in Guid iid, string id, ICefAudioSink sink, out nint instance)
    {
        ArgumentNullException.ThrowIfNull(sink);
        Guid asked = iid;
        instance = 0;
        if (sink.IsTracing)
        {
            sink.Count(string.Create(CultureInfo.InvariantCulture, $"IMMDevice.Activate {asked}"), 1);
        }

        if (asked != typeof(IAudioClient).GUID)
        {
            return false;
        }

        sink.Count("DENICE IAudioClient activations", 1);
        if (sink.IsTracing)
        {
            sink.Note(string.Create(CultureInfo.InvariantCulture, $"IMMDevice.Activate IAudioClient on {id} -> DENICE client"));
        }

        // Chromium's COM reference owns the client; it is in the mix only while Chromium has it started.
        instance = ServiceLookup.Get<IComRuntime>().Expose(new RedirectedAudioClient(sink.OpenRenderClient(id), id, sink), asked);
        return true;
    }
}
