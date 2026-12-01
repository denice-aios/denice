// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>A libpulse client's callback and its userdata, as the client handed them over; only the owner calls it.</summary>
/// <param name="Procedure">The function, or zero for none.</param>
/// <param name="Userdata">The userdata.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PulseCallback(nint Procedure, nint Userdata)
{
    /// <summary>Gets a value indicating whether a function is set.</summary>
    internal bool IsSet => Procedure != 0;
}
