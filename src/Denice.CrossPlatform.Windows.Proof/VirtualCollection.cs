// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;
using Denice.CrossPlatform.Windows.Native;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>The render enumeration on a host with no render endpoint: the one virtual endpoint.</summary>
/// <param name="sink">The redirection's sink, which the virtual endpoint's clients report to.</param>
[GeneratedComClass]
internal sealed partial class VirtualCollection(ICefAudioSink sink) : IMMDeviceCollection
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
        device = index == 0 ? VirtualEndpointEnumerator.Virtual(sink) : 0;
        return index == 0 ? ComNative.Ok : InvalidArgument;
    }
}
