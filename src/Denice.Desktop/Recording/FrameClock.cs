// Copyright (c) Denice.ai. All rights reserved.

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

    private FrameClock(TimeProvider clock, int framesPerSecond)
    {
        Clock = clock;
        FramesPerSecond = framesPerSecond;
        OriginTimestamp = clock.GetTimestamp();
    }

    /// <summary>Gets the run's clock.</summary>
    internal TimeProvider Clock { get; }

    /// <summary>Gets the frame slots per second, the video timestamp rate.</summary>
    internal int FramesPerSecond { get; }

    /// <summary>Gets the origin shared by the frames and the audio track.</summary>
    internal long OriginTimestamp { get; }

    /// <summary>Gets the time since the origin.</summary>
    internal TimeSpan Elapsed => Clock.GetElapsedTime(OriginTimestamp);

    /// <summary>Starts a timeline at the clock's current time.</summary>
    /// <param name="clock">The run's clock.</param>
    /// <param name="framesPerSecond">The frame slots per second.</param>
    /// <returns>The timeline, with no frame taken yet.</returns>
    internal static FrameClock Start(TimeProvider clock, int framesPerSecond = DefaultFramesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(framesPerSecond);
        return new(clock, framesPerSecond);
    }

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
