// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Renders the run's frames on the main thread's own ticks, one 60 Hz slot check per tick, so a run's tests over a
/// <see cref="PacingClock"/> keep exact frame counts; the frames thread itself is tested in <see cref="FrameThreadTests"/>.
/// </summary>
internal sealed class InlineFrameRunner : IFrameRunner
{
    private readonly DesktopFrames _frames;
    private bool _rendering;

    private InlineFrameRunner(DesktopFrames frames) => _frames = frames;

    /// <inheritdoc />
    public void StartFrames(Func<IVideoEncoder>? encoders)
    {
        _frames.Start(encoders);
        _rendering = true;
    }

    /// <inheritdoc />
    public void StopRendering() => _rendering = false;

    /// <inheritdoc />
    public void Invoke(Action work) => work();

    /// <inheritdoc />
    public void Post(Action work) => work();

    /// <inheritdoc />
    public bool TakeRendered() => _rendering && _frames.Render();

    /// <inheritdoc />
    public void ThrowIfFailed()
    {
        // Failures are thrown where they happen: on the main thread.
    }

    /// <inheritdoc />
    public void Dispose() => _rendering = false;

    /// <summary>Creates the runner over a run's frames.</summary>
    /// <param name="frames">The run's frames.</param>
    /// <param name="clock">The run's clock, unused: the main thread paces the frames.</param>
    /// <returns>The runner.</returns>
    internal static IFrameRunner Create(DesktopFrames frames, TimeProvider clock) => new InlineFrameRunner(frames);
}
