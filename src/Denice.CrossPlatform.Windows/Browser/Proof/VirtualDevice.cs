// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;
using Denice.CrossPlatform.Browser;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// Redirection proof build only: the one virtual render endpoint the enumerator supplies when the system has none (hosted
/// runners). Activate(IAudioClient) returns a DENICE client; it has no real device and an empty property store. Normal
/// builds do not compile this file.
/// </summary>
[GeneratedComClass]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Audio redirection proof: COM out pointers are unmanaged.")]
internal sealed unsafe partial class VirtualDevice : IMMDevice, IMMEndpoint, IPropertyStore
{
    private readonly TimeProvider _clock;

    /// <summary>Initializes a new instance of the <see cref="VirtualDevice"/> class.</summary>
    /// <param name="clock">The injected clock.</param>
    internal VirtualDevice(TimeProvider clock) => _clock = clock;

    /// <inheritdoc />
    public int Activate(Guid* iid, uint context, nint parameters, nint* instance)
    {
        if (RedirectingDevice.TryActivateClient(iid, RedirectingEnumerator.VirtualId, _clock, instance))
        {
            return ComNative.Ok;
        }

        AudioTrace.Note($"IMMDevice.Activate {*iid} on {RedirectingEnumerator.VirtualId} -> E_NOINTERFACE (virtual)");
        *instance = 0;
        return ComNative.NoInterface;
    }

    /// <inheritdoc />
    public int OpenPropertyStore(uint access, nint* store)
    {
        *store = ComNative.Expose(this, typeof(IPropertyStore).GUID);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetId(nint* id)
    {
        *id = ComNative.TaskString(RedirectingEnumerator.VirtualId);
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
        *flow = 0;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetCount(uint* count)
    {
        *count = 0;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetAt(uint index, void* key) => unchecked((int)0x80070057);

    /// <inheritdoc />
    public int GetValue(void* key, void* value)
    {
        // An empty PROPVARIANT (VT_EMPTY): the virtual endpoint has no friendly name or form factor.
        new Span<byte>(value, 24).Clear();
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int SetValue(void* key, void* value) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int Commit() => ComNative.Ok;
}
