// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// The one virtual render endpoint the proof's endpoint source supplies when the system has none (hosted runners).
/// Activate(IAudioClient) returns a DENICE client; it has no real device and an empty property store.
/// </summary>
/// <param name="clock">The injected clock.</param>
[GeneratedComClass]
internal sealed partial class VirtualDevice(TimeProvider clock) : IMMDevice, IMMEndpoint, IPropertyStore
{
    // E_INVALIDARG; DEVICE_STATE_ACTIVE; an empty PROPVARIANT's size.
    private const int InvalidArgument = unchecked((int)0x80070057);
    private const uint ActiveState = 1;
    private const int PropertyValueBytes = 24;
    private static readonly IComRuntime Com = ComNative.Com;

    /// <inheritdoc />
    public int Activate(in Guid iid, uint context, nint parameters, out nint instance)
    {
        if (RedirectingDevice.TryActivateClient(iid, VirtualEndpointEnumerator.VirtualId, clock, out instance))
        {
            return ComNative.Ok;
        }

        AudioTrace.Note($"IMMDevice.Activate {iid} on {VirtualEndpointEnumerator.VirtualId} -> E_NOINTERFACE (virtual)");
        return ComNative.NoInterface;
    }

    /// <inheritdoc />
    public int OpenPropertyStore(uint access, out nint store)
    {
        store = Com.Expose(this, typeof(IPropertyStore).GUID);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetId(out nint id)
    {
        id = ComNative.TaskString(VirtualEndpointEnumerator.VirtualId);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetState(out uint state)
    {
        state = ActiveState;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetDataFlow(out int flow)
    {
        flow = 0;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetCount(out uint count)
    {
        count = 0;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetAt(uint index, nint key) => InvalidArgument;

    /// <inheritdoc />
    public int GetValue(nint key, nint value)
    {
        // An empty PROPVARIANT (VT_EMPTY): the virtual endpoint has no friendly name or form factor.
        Com.Borrow<byte>(value, PropertyValueBytes).Clear();
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int SetValue(nint key, nint value) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int Commit() => ComNative.Ok;
}
