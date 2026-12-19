// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>A browser engine stream's sample specification as values (<see cref="IPulseRedirectionTarget.StreamCreated"/>).</summary>
/// <param name="Format">The pa_sample_format_t (3 S16LE, 5 FLOAT32LE, ...).</param>
/// <param name="Rate">The rate.</param>
/// <param name="Channels">The channels.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct PulseStreamFormat(int Format, int Rate, int Channels);
