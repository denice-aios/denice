// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;
using Denice.CrossPlatform.Windows.Browser;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>The render enumeration on a host with no render endpoint: the one virtual endpoint.</summary>
/// <param name="owner">The enumerator that creates the virtual endpoint.</param>
[GeneratedComClass]
internal sealed partial class VirtualCollection(VirtualEndpointEnumerator owner) : IMMDeviceCollection
{
    // E_INVALIDARG.
    private const int InvalidArgument = unchecked((int)0x80070057);

    /// <inheritdoc />
    public int GetCount(out uint count)
    {
        count = 1;
        return ComNative.Ok;
    }

    /// <inheritdoc />
    public int Item(uint index, out nint device)
    {
        device = index == 0 ? owner.Virtual() : 0;
        return index == 0 ? ComNative.Ok : InvalidArgument;
    }
}
