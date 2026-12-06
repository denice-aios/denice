// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Recording;

/// <summary>
/// The run's frame timeline, shared by the desktop's renderer, the video frames and the audio track: one origin on the
/// run's clock, and at most one monotonic frame per slot (60 Hz). Not thread-safe: the desktop's main thread owns it.
/// </summary>
internal sealed class FrameClock
{
    /// <summary>The desktop's frame rate.</summary>
    internal const int DefaultFramesPerSecond = 60;

    private long _lastFrame = -1;

    private FrameClock(int framesPerSecond)
    {
        FramesPerSecond = framesPerSecond;
        OriginTimestamp = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        System.Console.Error.WriteLine($"PROBE origin ts {OriginTimestamp} freq {ServiceLookup.Get<TimeProvider>().TimestampFrequency} sw {System.Diagnostics.Stopwatch.GetTimestamp()} swfreq {System.Diagnostics.Stopwatch.Frequency}");
    }

    /// <summary>Gets the frame slots per second, the video timestamp rate.</summary>
    internal int FramesPerSecond { get; }

    /// <summary>Gets the origin shared by the frames and the audio track.</summary>
    internal long OriginTimestamp { get; }

    /// <summary>Gets the time since the origin.</summary>
    internal TimeSpan Elapsed => ServiceLookup.Get<TimeProvider>().GetElapsedTime(OriginTimestamp);

    /// <summary>
    /// Gets a timestamp of the run's clock in host nanoseconds: the base the browser mixer stamps its cycles on, and the
    /// recording places their audio by.
    /// </summary>
    /// <param name="timestamp">The timestamp on the run's clock.</param>
    /// <returns>The same moment in nanoseconds.</returns>
    /// <exception cref="OverflowException">The timestamp lies past what nanoseconds can hold.</exception>
    internal static long Nanoseconds(long timestamp) =>
        Nanoseconds(timestamp, ServiceLookup.Get<TimeProvider>().TimestampFrequency);

    /// <summary>
    /// Gets a timestamp of a clock in host nanoseconds, for the mixer outputs and speech captures that stamp audio with the
    /// clock they were given: exact, with no rounding through floating point.
    /// </summary>
    /// <param name="timestamp">The timestamp.</param>
    /// <param name="frequency">The clock's timestamps per second.</param>
    /// <returns>The same moment in nanoseconds.</returns>
    /// <exception cref="OverflowException">The timestamp lies past what nanoseconds can hold.</exception>
    internal static long Nanoseconds(long timestamp, long frequency) =>
        checked((long)((Int128)timestamp * 1_000_000_000 / frequency));

    /// <summary>Starts a timeline at the run's clock's current time.</summary>
    /// <param name="framesPerSecond">The frame slots per second.</param>
    /// <returns>The timeline, with no frame taken yet.</returns>
    internal static FrameClock Start(int framesPerSecond = DefaultFramesPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(framesPerSecond);
        return new(framesPerSecond);
    }

    /// <summary>
    /// Gets a time on this timeline in host nanoseconds (<see cref="Nanoseconds(long)"/>), so the mixer can play a sound at it
    /// whether or not a frame is drawn then.
    /// </summary>
    /// <param name="seconds">The time since the origin.</param>
    /// <returns>The time in host nanoseconds.</returns>
    internal long HostNanoseconds(double seconds) =>
        checked(Nanoseconds(OriginTimestamp) + (long)Math.Round(seconds * 1_000_000_000));

    /// <summary>Takes the current slot's frame unless that slot was already taken; missed slots are skipped, never replayed.</summary>
    /// <param name="frameIndex">The zero-based frame of the current slot.</param>
    /// <param name="seconds">The time since the origin.</param>
    /// <returns>Whether the slot is new.</returns>
    internal bool TryNextFrame(out long frameIndex, out double seconds)
    {
        seconds = Elapsed.TotalSeconds;
        frameIndex = (long)(seconds * FramesPerSecond);
        if (frameIndex <= _lastFrame)
        {
            return false;
        }

        _lastFrame = frameIndex;
        return true;
    }
}
