// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// The one virtual render endpoint the proof's endpoint source supplies when the system has none (hosted runners).
/// Activate(IAudioClient) returns a DENICE client; it has no real device, and its property store holds only a friendly name.
/// </summary>
/// <param name="sink">The redirection's sink, which the endpoint's clients report to.</param>
[GeneratedComClass]
internal sealed partial class VirtualDevice(ICefAudioSink sink) : IMMDevice, IMMEndpoint, IPropertyStore
{
    // E_INVALIDARG; DEVICE_STATE_ACTIVE; an empty PROPVARIANT's size.
    private const int InvalidArgument = unchecked((int)0x80070057);
    private const uint ActiveState = 1;
    private const int PropertyValueBytes = 24;

    // PKEY_Device_FriendlyName ({a45c254e-df1c-4efd-8020-67d146a850e0}, 14); a PROPERTYKEY's size; VT_LPWSTR and where a
    // PROPVARIANT's value starts (after its type and three reserved words).
    private const uint FriendlyNameId = 14;
    private const int PropertyKeyBytes = 20;
    private const ushort WideStringType = 31;
    private const int VariantValueOffset = 8;
    private const string FriendlyName = "DENICE virtual render endpoint";
    private static readonly Guid FriendlyNameFormat = new("a45c254e-df1c-4efd-8020-67d146a850e0");

    /// <inheritdoc />
    public int Activate(in Guid iid, uint context, nint parameters, out nint instance)
    {
        if (RedirectingDevice.TryActivateClient(iid, VirtualEndpointEnumerator.VirtualId, sink, out instance))
        {
            return ComNative.Ok;
        }

        ServiceLookup.Get<IAudioTrace>().Note($"IMMDevice.Activate {iid} on {VirtualEndpointEnumerator.VirtualId} -> E_NOINTERFACE (virtual)");
        return ComNative.NoInterface;
    }

    /// <inheritdoc />
    public int OpenPropertyStore(uint access, out nint store)
    {
        store = ServiceLookup.Get<IComRuntime>().Expose(this, typeof(IPropertyStore).GUID);
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int GetId(out nint id)
    {
        id = ServiceLookup.Get<IComShapes>().TaskString(VirtualEndpointEnumerator.VirtualId);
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
        // The friendly name as a VT_LPWSTR PROPVARIANT (the caller frees the string with PropVariantClear): Chromium lists
        // only endpoints with a string friendly name, so without it the page sees no audio output at all. Every other
        // property is an empty PROPVARIANT (VT_EMPTY): the virtual endpoint has no form factor.
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        Span<byte> variant = com.Borrow<byte>(value, PropertyValueBytes);
        variant.Clear();
        ReadOnlySpan<byte> property = com.Borrow<byte>(key, PropertyKeyBytes);
        if (new Guid(property[..16]) == FriendlyNameFormat && BinaryPrimitives.ReadUInt32LittleEndian(property[16..]) == FriendlyNameId)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(variant, WideStringType);
            nint name = ServiceLookup.Get<IComShapes>().TaskString(FriendlyName);
            MemoryMarshal.Write(variant[VariantValueOffset..], in name);
        }

        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int SetValue(nint key, nint value) => ComNative.NotImplemented;

    /// <inheritdoc />
    public int Commit() => ComNative.Ok;
}
