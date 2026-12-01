// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>struct timeval, the wall-clock time libpulse's mainloop time events are due at.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PulseTimeValue
{
    /// <summary>Seconds.</summary>
    public long Seconds;

    /// <summary>Microseconds within the second.</summary>
    public long Microseconds;

    /// <summary>Gets this time later by some microseconds, normalized as pa_timeval_add does.</summary>
    /// <param name="microseconds">The microseconds to add.</param>
    /// <returns>The later time.</returns>
    internal readonly PulseTimeValue Add(ulong microseconds)
    {
        long total = Microseconds + checked((long)microseconds);
        return new PulseTimeValue { Seconds = Seconds + (total / 1_000_000), Microseconds = total % 1_000_000 };
    }
}
