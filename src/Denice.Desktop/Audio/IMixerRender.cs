// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Failures;

namespace Denice.Desktop.Audio;

/// <summary>Fills one output cycle on the device's real-time thread: no locks, no allocation.</summary>
public interface IMixerRender
{
    /// <summary>Gets the run's audio recorder, which the output's own native callback reports its failures through.</summary>
    CallbackFailures Failures { get; }

    /// <summary>Fills one cycle.</summary>
    /// <param name="left">The left channel to fill.</param>
    /// <param name="right">The right channel to fill.</param>
    /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
    [AllocationFree]
    void RenderCycle(Span<float> left, Span<float> right, long hostNanoseconds);
}
