// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>A stream's buffer lengths in bytes, as values (pa_buffer_attr); <see cref="uint.MaxValue"/> leaves a length to the server.</summary>
/// <param name="MaximumLength">maxlength.</param>
/// <param name="TargetLength">tlength.</param>
/// <param name="Prebuffer">prebuf.</param>
/// <param name="MinimumRequest">minreq.</param>
/// <param name="FragmentSize">fragsize.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct PulseBufferLengths(uint MaximumLength, uint TargetLength, uint Prebuffer, uint MinimumRequest, uint FragmentSize);
