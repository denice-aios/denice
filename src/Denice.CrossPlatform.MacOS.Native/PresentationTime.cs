// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>The blittable Core Media <c>CMTime</c>: what an Objective-C message passes to AVFoundation and what the Core Media clock and sample-buffer calls take and return.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct PresentationTime
{
    /// <summary>Timestamp numerator.</summary>
    internal readonly long Value;

    /// <summary>Timestamp denominator.</summary>
    internal readonly int Timescale;

    /// <summary>Core Media validity flags.</summary>
    internal readonly uint Flags;

    /// <summary>Timeline epoch.</summary>
    internal readonly long Epoch;

    /// <summary>Initializes a new instance of the <see cref="PresentationTime"/> struct as a valid time.</summary>
    /// <param name="value">The numerator.</param>
    /// <param name="timescale">The timestamp timescale.</param>
    internal PresentationTime(long value, int timescale)
    {
        Value = value;
        Timescale = timescale;
        Flags = 1;
        Epoch = 0;
    }
}
