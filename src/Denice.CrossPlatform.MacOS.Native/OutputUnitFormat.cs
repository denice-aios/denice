// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>The stream format a client set on an output unit's input: rate, sample layout, channels and sample size.</summary>
/// <param name="SampleRate">The sample rate.</param>
/// <param name="Flags">The Core Audio format flags.</param>
/// <param name="ChannelsPerFrame">The channel count.</param>
/// <param name="BitsPerChannel">The bits per sample.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct OutputUnitFormat([property: AllocationFree] double SampleRate, [property: AllocationFree] uint Flags, [property: AllocationFree] uint ChannelsPerFrame, [property: AllocationFree] uint BitsPerChannel)
{
    /// <summary>Gets a value indicating whether the samples are packed native floats, one channel per buffer: the layout the
    /// mixer pulls.</summary>
    public bool MatchesMixerLayout => Flags == AudioStreamFormat.FloatNonInterleavedFlags;
}
