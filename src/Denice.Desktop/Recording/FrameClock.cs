// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Recording;

/// <summary>
/// The run's frame timeline, shared by the desktop's renderer, the video frames and the audio track: one origin on the
/// run's clock, and at most one monotonic frame per slot (60 Hz). Its origin and rate never change, so any thread may read
/// its time; each gate on its slots (<see cref="TryNextSlot"/>) is kept by the one thread that uses it: the frames thread's
/// rendered frames (<see cref="TryNextFrame"/>) and the main thread's frame requests to the browser.
/// </summary>
public sealed class FrameClock
{
    /// <summary>The desktop's frame rate.</summary>
    internal const int DefaultFramesPerSecond = 60;

    private long _lastFrame = -1;

    private FrameClock(int framesPerSecond)
    {
        FramesPerSecond = framesPerSecond;
        OriginTimestamp = ServiceLookup.Get<TimeProvider>().GetTimestamp();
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
    public static long Nanoseconds(long timestamp) =>
        Nanoseconds(timestamp, ServiceLookup.Get<TimeProvider>().TimestampFrequency);

    /// <summary>
    /// Gets a timestamp of a clock in host nanoseconds, for the mixer outputs and speech captures that stamp audio with the
    /// clock they were given: exact, with no rounding through floating point.
    /// </summary>
    /// <param name="timestamp">The timestamp.</param>
    /// <param name="frequency">The clock's timestamps per second.</param>
    /// <returns>The same moment in nanoseconds.</returns>
    /// <exception cref="OverflowException">The timestamp lies past what nanoseconds can hold.</exception>
    public static long Nanoseconds(long timestamp, long frequency) =>
        checked((long)((Int128)timestamp * 1_000_000_000 / frequency));

    /// <summary>Gets a moment in host nanoseconds as a timestamp of the run's clock: the reverse of <see cref="Nanoseconds(long)"/>.</summary>
    /// <param name="nanoseconds">The moment in host nanoseconds.</param>
    /// <returns>The run's clock's timestamp.</returns>
    /// <exception cref="OverflowException">The moment lies past what a timestamp can hold.</exception>
    internal static long Timestamp(long nanoseconds) =>
        checked((long)((Int128)nanoseconds * ServiceLookup.Get<TimeProvider>().TimestampFrequency / 1_000_000_000));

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
    internal bool TryNextFrame(out long frameIndex, out double seconds) => TryNextSlot(ref _lastFrame, out frameIndex, out seconds);

    /// <summary>
    /// Takes the current slot for one gate unless the gate took it already; missed slots are skipped, never replayed. The
    /// caller keeps the gate, the last slot it took (-1 before the first), on the one thread that uses it.
    /// </summary>
    /// <param name="lastSlot">The gate: the last slot taken, set to the current slot when it is new.</param>
    /// <param name="slot">The zero-based current slot.</param>
    /// <param name="seconds">The time since the origin.</param>
    /// <returns>Whether the slot is new to the gate.</returns>
    internal bool TryNextSlot(ref long lastSlot, out long slot, out double seconds)
    {
        seconds = Elapsed.TotalSeconds;
        slot = (long)(seconds * FramesPerSecond);
        if (slot <= lastSlot)
        {
            return false;
        }

        lastSlot = slot;
        return true;
    }
}
