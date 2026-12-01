// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The time a render callback is given. <see cref="Stamp"/> is the Core Audio <c>AudioTimeStamp</c> of the output cycle in
/// progress, passed on unchanged, or zero when the source is pulled on its own clock: then <see cref="IAudioToolbox"/>
/// builds a stamp from <see cref="HostTime"/>, valid as a host time, and from <see cref="SampleTime"/>, valid as a sample
/// time only when it is given. A pull on a cycle with no sample time (an output that is not a device) therefore carries a
/// host time alone, so Chromium's render callback does not track a sample clock that never advances. Only the owner reads
/// the stamp's memory.
/// </summary>
/// <param name="Stamp">The output cycle's AudioTimeStamp, or zero.</param>
/// <param name="SampleTime">The sample time, in the pulled source's own frames, when <paramref name="Stamp"/> is zero and
/// the source has its own sample clock; otherwise <see langword="null"/>.</param>
/// <param name="HostTime">The cycle's host time, in host ticks.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct AudioRenderTime(nint Stamp, double? SampleTime, ulong HostTime);
