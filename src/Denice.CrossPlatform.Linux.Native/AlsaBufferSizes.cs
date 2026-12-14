// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>What <c>snd_pcm_get_params</c> reports (<see cref="IAlsaRedirectionTarget.BufferSizes"/>).</summary>
/// <param name="BufferFrames">The buffer size in frames.</param>
/// <param name="PeriodFrames">The period size in frames.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct AlsaBufferSizes(ulong BufferFrames, ulong PeriodFrames);
