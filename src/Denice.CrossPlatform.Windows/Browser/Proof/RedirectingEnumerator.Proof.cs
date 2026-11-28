// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// Redirection proof build only: with no render endpoint (hosted runners), the enumerator supplies one
/// <see cref="VirtualDevice"/> as the default and the only render endpoint. Normal builds do not compile this file, so
/// they always use the system's real endpoints.
/// </summary>
internal sealed unsafe partial class RedirectingEnumerator
{
    /// <summary>The virtual endpoint's id.</summary>
    internal const string VirtualId = "{0.0.0.00000000}.{denice-virtual-render-endpoint}";

    private const int All = 2;

    /// <summary>Creates the virtual endpoint's COM pointer.</summary>
    /// <returns>The IMMDevice.</returns>
    internal nint Virtual() => ComNative.Expose(new VirtualDevice(_clock), typeof(IMMDevice).GUID);

    partial void SupplyVirtualEndpoints(int flow, uint stateMask, nint* devices, ref int status)
    {
        uint* counted = stackalloc uint[1];
        counted[0] = 0;
        if (status == ComNative.Ok && *devices != 0)
        {
            _ = ComNative.Wrap<IMMDeviceCollection>(*devices).GetCount(counted);
        }

        uint count = counted[0];

        RedirectionDiagnostics.Note($"IMMDeviceEnumerator.EnumAudioEndpoints flow {flow} mask 0x{stateMask:x} -> 0x{status:x8}, {count} real endpoints");
        if (flow is Render or All && count == 0 && (stateMask & 1) != 0)
        {
            _ = ComNative.Release(*devices);
            *devices = ComNative.Expose(new VirtualCollection(this), typeof(IMMDeviceCollection).GUID);
            RedirectionDiagnostics.Count("virtual endpoint supplied in EnumAudioEndpoints");
            status = ComNative.Ok;
        }
    }

    partial void SupplyVirtualDefault(nint* endpoint, ref int status, ref bool supplied)
    {
        if (status == ComNative.NotFound)
        {
            RedirectionDiagnostics.Count("virtual endpoint supplied as default");
            *endpoint = Virtual();
            status = ComNative.Ok;
            supplied = true;
        }
    }

    partial void SupplyVirtualDevice(string id, nint* device, ref bool supplied)
    {
        if (string.Equals(id, VirtualId, StringComparison.Ordinal))
        {
            *device = Virtual();
            supplied = true;
        }
    }

    /// <summary>The one-device collection returned when the system has no render endpoint.</summary>
    [GeneratedComClass]
    private sealed partial class VirtualCollection(RedirectingEnumerator owner) : IMMDeviceCollection
    {
        public int GetCount(uint* count)
        {
            *count = 1;
            return ComNative.Ok;
        }

        public int Item(uint index, nint* device)
        {
            *device = index == 0 ? owner.Virtual() : 0;
            return index == 0 ? ComNative.Ok : unchecked((int)0x80070057);
        }
    }
}
