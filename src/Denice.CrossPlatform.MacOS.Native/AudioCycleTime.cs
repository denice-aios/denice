// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The time a render callback is given: the host time of the output cycle in progress and, when the source has one, its
/// sample time. A time that the output unit's own cycle hands out also stands for that cycle's Core Audio time stamp, which
/// a pull made during that cycle passes on to Chromium unchanged; any other pull gets a stamp built from the host time and,
/// when it is given, the sample time.
/// </summary>
/// <param name="SampleTime">The sample time, in the pulled source's own frames; <see langword="null"/> when it has none.</param>
/// <param name="HostTime">The cycle's host time, in host ticks.</param>
[StructLayout(LayoutKind.Auto)]
[method: AllocationFree]
public readonly record struct AudioCycleTime([property: AllocationFree] double? SampleTime, [property: AllocationFree] ulong HostTime)
{
    /// <summary>Gets the output unit whose cycle made this time, or <see langword="null"/> for a time made elsewhere.</summary>
    internal OutputCycle? Cycle { get; init; }
}
