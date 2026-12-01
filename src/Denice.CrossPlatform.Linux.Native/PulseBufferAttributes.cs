// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>pa_buffer_attr.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PulseBufferAttributes
{
    /// <summary>maxlength.</summary>
    public uint MaximumLength;

    /// <summary>tlength.</summary>
    public uint TargetLength;

    /// <summary>prebuf.</summary>
    public uint Prebuffer;

    /// <summary>minreq.</summary>
    public uint MinimumRequest;

    /// <summary>fragsize.</summary>
    public uint FragmentSize;
}
