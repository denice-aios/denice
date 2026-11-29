// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices.Marshalling;
using Denice.CrossPlatform.Windows.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>A managed render or capture endpoint: its IAudioClient, when it has one, is the given fake client.</summary>
/// <param name="endpointId">The endpoint id.</param>
/// <param name="endpointFlow">The EDataFlow (0 render, 1 capture).</param>
/// <param name="client">The client Activate(IAudioClient) returns, or null for none.</param>
[GeneratedComClass]
[SuppressMessage("Security", "S6640", Justification = "Test fake of a COM interface with unmanaged out pointers.")]
internal sealed unsafe partial class FakeEndpoint(string endpointId, int endpointFlow, FakeAudioClient? client = null) : IMMDevice, IMMEndpoint
{
    private int _activations;

    /// <summary>Gets the Activate calls this endpoint answered itself.</summary>
    internal int Activations => Volatile.Read(ref _activations);

    /// <inheritdoc />
    public int Activate(Guid* iid, uint context, nint parameters, nint* instance)
    {
        _ = Interlocked.Increment(ref _activations);
        if (*iid == typeof(IAudioClient).GUID && client is not null)
        {
            *instance = ComNative.Expose(client, *iid);
            return ComNative.Ok;
        }

        *instance = 0;
        return ComNative.NoInterface;
    }

    /// <inheritdoc />
    public int OpenPropertyStore(uint access, nint* store)
    {
        *store = 0;
        return ComNative.NotImplemented;
    }

    /// <inheritdoc />
    public int GetId(nint* id)
    {
        *id = ComNative.TaskString(endpointId);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetState(uint* state)
    {
        *state = 1;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetDataFlow(int* flow)
    {
        *flow = endpointFlow;
        return ComNative.Ok;
    }
}
