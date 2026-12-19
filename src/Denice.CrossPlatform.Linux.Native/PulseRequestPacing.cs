// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>How the owner offers a taken PulseAudio stream's write requests on the engine's mainloop (<see cref="IPulseRedirectionHost.Install"/>).</summary>
/// <param name="PeriodMicroseconds">The time between ticks.</param>
/// <param name="RequestsPerTick">The most write requests offered per tick.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct PulseRequestPacing(ulong PeriodMicroseconds, int RequestsPerTick);
