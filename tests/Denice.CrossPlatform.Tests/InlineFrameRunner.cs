// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Renders the run's frames on the main thread's own ticks, one 60 Hz slot check per tick, so a run's tests over a
/// <see cref="PacingClock"/> keep exact frame counts; the frames thread itself is tested in <see cref="FrameThreadTests"/>.
/// A test fakes the registered <see cref="IFrameRunner"/> with it, over the fake window, which then refuses every call made under the frames' lock.
/// </summary>
internal sealed class InlineFrameRunner(FakeDesktopWindow window) : IFrameRunner
{
    private DesktopFrames? _frames;
    private bool _rendering;
    private Action? _every;

    /// <inheritdoc />
    public bool IsOpen => _frames is not null;

    private DesktopFrames Frames => _frames ?? throw new InvalidOperationException("The inline frame runner is not open.");

    /// <inheritdoc />
    public void Open(DesktopFrames frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (_frames is not null)
        {
            throw new InvalidOperationException("The inline frame runner is already open.");
        }

        _frames = frames;
        window.Frames = frames;
        _rendering = false;
    }

    /// <inheritdoc />
    public void Close()
    {
        _rendering = false;
        _frames?.EndDrawing();
        _frames = null;
    }

    /// <inheritdoc />
    public void StartFrames(Func<IVideoEncoder>? encoders)
    {
        Frames.Start(encoders);
        _rendering = true;
    }

    /// <inheritdoc />
    public void StopRendering() => _rendering = false;

    /// <inheritdoc />
    public void Invoke(Action work)
    {
        Pass();
        work();
    }

    /// <inheritdoc />
    public void Post(Action work) => Invoke(work);

    /// <inheritdoc />
    public void Every(Action pass) => _every = pass;

    /// <inheritdoc />
    public bool TakeRendered()
    {
        Pass();
        return _rendering && Frames.Render();
    }

    /// <inheritdoc />
    public void ThrowIfFailed()
    {
        // Failures are thrown where they happen: on the main thread.
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    // The frames thread's pass: the work set to run on every pass, while open.
    private void Pass()
    {
        if (_frames is not null)
        {
            _every?.Invoke();
        }
    }
}
