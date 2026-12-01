// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>pa_sample_spec.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PulseSampleSpec
{
    /// <summary>pa_sample_format_t.</summary>
    public int Format;

    /// <summary>The rate.</summary>
    public uint Rate;

    /// <summary>The channels.</summary>
    public byte Channels;
}
