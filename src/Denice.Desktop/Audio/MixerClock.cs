// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Desktop.Audio;

/// <summary>The mixer's clock: frames at its rate on the host clock its cycles are stamped with.</summary>
internal static class MixerClock
{
    // 48,000 frames a second is 6 frames every 125,000 nanoseconds. Each conversion splits its value at that period first,
    // so no product grows past the period: a host clock read after days of uptime (on a Mac, nanoseconds since boot) is
    // converted exactly, where multiplying it by the rate first would overflow a long after about 53 hours.
    private const long PeriodsPerSecond = 8_000;
    private const long PeriodNanoseconds = 1_000_000_000 / PeriodsPerSecond;
    private const long PeriodFrames = MixerCore.SampleRate / PeriodsPerSecond;

    /// <summary>Gets the frame nearest a moment, so the moment of any frame gives that frame back.</summary>
    /// <param name="nanoseconds">The moment, in host nanoseconds.</param>
    /// <returns>The frame.</returns>
    internal static long Frame(long nanoseconds)
    {
        long periods = Math.DivRem(nanoseconds, PeriodNanoseconds, out long within);
        return (periods * PeriodFrames) + (((within * PeriodFrames) + (PeriodNanoseconds / 2)) / PeriodNanoseconds);
    }

    /// <summary>Gets the moment a frame starts at.</summary>
    /// <param name="frame">The frame.</param>
    /// <returns>The moment, in host nanoseconds.</returns>
    internal static long Nanoseconds(long frame)
    {
        long periods = Math.DivRem(frame, PeriodFrames, out long within);
        return (periods * PeriodNanoseconds) + (within * PeriodNanoseconds / PeriodFrames);
    }
}
