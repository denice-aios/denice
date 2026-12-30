// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The Core Audio render cycle in progress: its time, whose AudioTimeStamp Chromium's render callbacks and AudioConverter
/// receive. Written by the render thread before each cycle, read by the redirected streams during it. One is registered:
/// the mixer's output renders it and every redirected stream reads it.
/// </summary>
internal sealed class CoreAudioCycle
{
    private double _sampleThrough = double.NaN;
    private long _placementOrigin;
    private long _placementFrames;

    /// <summary>
    /// Initializes a new instance of the <see cref="CoreAudioCycle"/> class, before the first cycle.
    /// </summary>
    internal CoreAudioCycle()
    {
    }

    /// <summary>Gets the time of the cycle in progress, or <see langword="null"/> before the first cycle.</summary>
    internal AudioCycleTime? Time { get; private set; }

    /// <summary>
    /// Runs one Core Audio render cycle into the output's two non-interleaved channels. The cycle's host time stamps what the
    /// mixer records, as before; the output unit's own sample counter places the warm-up's lead and cue and decides when a
    /// cycle is placed again: a cycle whose sample time follows the cycle before it is consecutive, whatever its host stamp
    /// says, and a forward gap moves the placement by exactly that many frames, so a real skip stays a skip. A cycle with no
    /// valid sample time, or one that goes back, starts the placement again at its host time.
    /// </summary>
    /// <param name="render">The mixer.</param>
    /// <param name="time">The cycle's time, which stands for its AudioTimeStamp during the cycle.</param>
    /// <param name="left">The left channel; its length is the cycle's frames.</param>
    /// <param name="right">The right channel.</param>
    internal void Render(IMixer render, AudioCycleTime time, Span<float> left, Span<float> right)
    {
        Time = time;
        long host = ServiceLookup.Get<ICoreMedia>().HostTimeToNanoseconds(time.HostTime);
        ServiceLookup.Get<ICoreAudioProbe>().OnCycle(host, left.Length, render);
        long placement = Placement(time.SampleTime, host, Math.Min(left.Length, right.Length));
        render.RenderCycle(left, right, host, host, host, placement);
    }

    // The cycle's first moment on the output's sample sequence, counted in frames from the sequence's origin so no rounding
    // adds up, from the output unit's sample time (in the mixer's frames, the unit's client format).
    private long Placement(double? sampleTime, long host, int frames)
    {
        double gap = sampleTime is { } sample && double.IsFinite(sample) && double.IsFinite(_sampleThrough)
            ? Math.Round(sample - _sampleThrough)
            : double.NaN;
        if (gap >= 0)
        {
            _placementFrames += (long)gap;
        }
        else
        {
            _placementOrigin = host;
            _placementFrames = 0;
        }

        long placement = _placementOrigin + FrameClock.Nanoseconds(_placementFrames, IMixer.SampleRate);
        _placementFrames += frames;
        _sampleThrough = sampleTime is { } next && double.IsFinite(next) ? next + frames : double.NaN;
        return placement;
    }
}
