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
    private readonly Queue<Action> _held = new();
    private DesktopFrames? _frames;
    private bool _rendering;
    private Action? _every;

    /// <inheritdoc />
    public bool IsOpen => _frames is not null;

    /// <summary>
    /// Gets or sets a value indicating whether posted work waits for the next pass, as on the frames thread, which runs the
    /// work set for every pass first and posted work after; otherwise posted work runs at once.
    /// </summary>
    internal bool HoldsPostedWork { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the runner is held after the first frame, as a frames thread held in a slow
    /// present or recording: its ticks render nothing.
    /// </summary>
    internal bool Held { get; set; }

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
        // As the frames thread, its last pass runs what is left before it ends.
        Pass();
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
    public void Post(Action work)
    {
        if (HoldsPostedWork && _frames is not null)
        {
            _held.Enqueue(work);
            return;
        }

        Invoke(work);
    }

    /// <inheritdoc />
    public void Every(Action pass) => _every = pass;

    /// <inheritdoc />
    public void Tick()
    {
        Pass();
        if (_rendering && !Held)
        {
            _ = Frames.Render();
        }
    }

    /// <inheritdoc />
    public void ThrowIfFailed()
    {
        // Failures are thrown where they happen: on the main thread.
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    // The frames thread's pass: the work set to run on every pass, then the posted work held for it, while open.
    private void Pass()
    {
        if (_frames is null)
        {
            return;
        }

        _every?.Invoke();
        while (_held.TryDequeue(out Action? work))
        {
            work();
        }
    }
}
