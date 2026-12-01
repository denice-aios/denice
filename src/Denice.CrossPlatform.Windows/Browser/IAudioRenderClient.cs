// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>IAudioRenderClient, in vtable order.</summary>
[GeneratedComInterface]
[Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
internal partial interface IAudioRenderClient
{
    /// <summary>GetBuffer.</summary>
    /// <param name="frames">The frames asked for.</param>
    /// <param name="data">Receives the buffer.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int GetBuffer(uint frames, out nint data);

    /// <summary>ReleaseBuffer.</summary>
    /// <param name="frames">The frames written.</param>
    /// <param name="flags">The AUDCLNT_BUFFERFLAGS.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int ReleaseBuffer(uint frames, uint flags);
}
