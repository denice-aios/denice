// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The Core Audio render cycle in progress: its time, whose AudioTimeStamp Chromium's render callbacks and AudioConverter
/// receive. Written by the render thread before each cycle, read by the redirected streams during it. One is registered:
/// the mixer's output renders it and every redirected stream reads it.
/// </summary>
internal sealed class CoreAudioCycle
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CoreAudioCycle"/> class, before the first cycle.
    /// </summary>
    internal CoreAudioCycle()
    {
    }

    /// <summary>Gets the time of the cycle in progress, or <see langword="null"/> before the first cycle.</summary>
    internal AudioCycleTime? Time { get; private set; }

    /// <summary>Runs one Core Audio render cycle into the output's two non-interleaved channels.</summary>
    /// <param name="render">The mixer render.</param>
    /// <param name="time">The cycle's time, which stands for its AudioTimeStamp during the cycle.</param>
    /// <param name="left">The left channel; its length is the cycle's frames.</param>
    /// <param name="right">The right channel.</param>
    internal void Render(IMixerRender render, AudioCycleTime time, Span<float> left, Span<float> right)
    {
        Time = time;
        long host = ServiceLookup.Get<ICoreMedia>().HostTimeToNanoseconds(time.HostTime);
        ServiceLookup.Get<ICoreAudioProbe>().OnCycle(host, left.Length, render);
        render.RenderCycle(left, right, host);
    }
}
