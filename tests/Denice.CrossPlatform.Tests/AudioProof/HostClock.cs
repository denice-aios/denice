// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The host time base the audio proofs compare in: the injected clock's timestamp in milliseconds, the same base the mixer
/// outputs stamp each cycle with (in nanoseconds) and the page-clock measurement maps performance.now() onto.
/// </summary>
internal static class HostClock
{
    /// <summary>Gets the clock's current timestamp in milliseconds.</summary>
    /// <param name="clock">The injected clock.</param>
    /// <returns>Host milliseconds.</returns>
    internal static double Milliseconds(TimeProvider clock) => clock.GetTimestamp() * (1000.0 / clock.TimestampFrequency);
}
