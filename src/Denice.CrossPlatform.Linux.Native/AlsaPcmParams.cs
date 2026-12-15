// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>The arguments of <c>snd_pcm_set_params</c>, as values (<see cref="IAlsaRedirectionTarget.SetParams"/>).</summary>
/// <param name="Format">The SND_PCM_FORMAT_* (2 S16_LE, 14 FLOAT_LE, ...).</param>
/// <param name="Access">The SND_PCM_ACCESS_* (3 RW_INTERLEAVED).</param>
/// <param name="Channels">The channels.</param>
/// <param name="Rate">The rate.</param>
/// <param name="Resample">Whether resampling is allowed.</param>
/// <param name="LatencyMicroseconds">The requested latency.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct AlsaPcmParams(int Format, int Access, uint Channels, uint Rate, bool Resample, uint LatencyMicroseconds);
