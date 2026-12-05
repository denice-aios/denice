// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Denice.Desktop.Recording;

namespace Denice.Desktop.Frames;

/// <summary>
/// The frames thread: it starts the run's frames and recording, then renders every 60 Hz slot (<see cref="DesktopFrames"/>)
/// on its own, so the window keeps drawing while the desktop's main thread is busy, such as while the browser starts; the
/// agreed start order is unchanged. Tim agreed: draw frames on their own render thread. The recording stays on this one
/// thread (its rule): the main thread hands it the recording's work, waiting for it (<see cref="Invoke"/>) or not
/// (<see cref="Post"/>, the browser's audio). The main thread learns of each rendered frame (<see cref="TakeRendered"/>),
/// which asks the browser for its next one, and a failure here ends the run there (<see cref="ThrowIfFailed"/>).
/// </summary>
internal sealed class FrameThread : IFrameRunner
{
    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(1);
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly DesktopFrames _frames;
    private readonly TimeProvider _clock;
    private readonly Thread _thread;
    private volatile bool _rendering;
    private volatile bool _stopping;
    private volatile ExceptionDispatchInfo? _failure;
    private long _rendered;
    private long _taken;

    private FrameThread(DesktopFrames frames, TimeProvider clock)
    {
        _frames = frames;
        _clock = clock;
        _thread = new Thread(Run) { IsBackground = true, Name = "Denice frames" };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stopping = true;
        if (Thread.CurrentThread != _thread)
        {
            _thread.Join();
        }
    }

    /// <inheritdoc />
    public void StartFrames(Func<IVideoEncoder>? encoders) => Invoke(() =>
    {
        _frames.Start(encoders);
        _ = Interlocked.Increment(ref _rendered);
        _rendering = true;
    });

    /// <inheritdoc />
    public void StopRendering() => Invoke(() => _rendering = false);

    /// <inheritdoc />
    public void Invoke(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (Thread.CurrentThread == _thread)
        {
            work();
            return;
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Enqueue(() =>
        {
            try
            {
                work();
                done.SetResult();
            }
            catch (Exception error) when (done.TrySetException(error))
            {
                // The waiting caller rethrows it.
            }
        });
        done.Task.GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public void Post(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        _work.Enqueue(() =>
        {
            try
            {
                work();
            }
            catch (Exception error) when (Fail(error))
            {
                // The main thread rethrows it.
            }
        });
    }

    /// <inheritdoc />
    public bool TakeRendered()
    {
        long rendered = Interlocked.Read(ref _rendered);
        bool any = rendered != _taken;
        _taken = rendered;
        return any;
    }

    /// <inheritdoc />
    public void ThrowIfFailed() => _failure?.Throw();

    /// <summary>Starts the frames thread over the run's frames, rendering nothing until <see cref="StartFrames"/>.</summary>
    /// <param name="frames">The run's frames, disposed after this thread.</param>
    /// <param name="clock">The run's clock, which paces the thread.</param>
    /// <returns>The running thread.</returns>
    internal static IFrameRunner Create(DesktopFrames frames, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(clock);
        var thread = new FrameThread(frames, clock);
        thread._thread.Start();
        return thread;
    }

    private bool Fail(Exception error)
    {
        _ = Interlocked.CompareExchange(ref _failure, ExceptionDispatchInfo.Capture(error), null);
        return true;
    }

    private void Run()
    {
        while (!_stopping)
        {
            RunWork();
            if (_rendering)
            {
                try
                {
                    if (_frames.Render())
                    {
                        _ = Interlocked.Increment(ref _rendered);
                    }
                }
                catch (Exception error) when (Fail(error))
                {
                    _rendering = false;
                }
            }

            Task.Delay(PumpInterval, _clock).GetAwaiter().GetResult();
        }

        RunWork();
    }

    private void RunWork()
    {
        while (_work.TryDequeue(out Action? work))
        {
            work();
        }
    }
}
