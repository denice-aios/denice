// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// One output unit started through <see cref="AudioToolbox.StartOutputUnit"/>, as its render callback finds it: the render
/// target and, only while the target renders a cycle, that cycle's Core Audio <c>AudioTimeStamp</c>. A time the cycle
/// hands out (<see cref="AudioCycleTime"/>) names this object, so a pull made during the cycle passes the cycle's own stamp
/// to Chromium unchanged, and a pull made after it gets a stamp of its own instead of a stale one.
/// </summary>
internal sealed class OutputCycle
{
    /// <summary>Initializes a new instance of the <see cref="OutputCycle"/> class.</summary>
    /// <param name="target">The render target.</param>
    internal OutputCycle(IAudioRenderTarget target) => Target = target;

    /// <summary>Gets the render target.</summary>
    internal IAudioRenderTarget Target { get; }

    /// <summary>Gets the AudioTimeStamp of the cycle in progress, or zero between cycles.</summary>
    internal nint Stamp { get; private set; }

    /// <summary>Render thread: a cycle starts, with its AudioTimeStamp.</summary>
    /// <param name="stamp">The cycle's AudioTimeStamp.</param>
    internal void Begin(nint stamp) => Stamp = stamp;

    /// <summary>Render thread: the cycle ended; its stamp is no longer valid.</summary>
    internal void End() => Stamp = 0;
}
