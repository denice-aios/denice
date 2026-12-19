// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Denice.Composition;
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
    private DesktopFrames? _frames;
    private Thread? _thread;
    private volatile bool _rendering;
    private volatile bool _stopping;
    private volatile ExceptionDispatchInfo? _failure;
    private volatile Action? _every;
    private long _rendered;
    private long _taken;

    /// <summary>
    /// Initializes a new instance of the <see cref="FrameThread"/> class: closed, with no thread. Made only in the
    /// assembly's Register method.
    /// </summary>
    internal FrameThread()
    {
    }

    /// <inheritdoc />
    public bool IsOpen => _thread is not null;

    private DesktopFrames Frames => _frames ?? throw new InvalidOperationException("The frames thread is not open.");

    /// <inheritdoc />
    public void Open(DesktopFrames frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (_thread is not null)
        {
            throw new InvalidOperationException("The frames thread is already open.");
        }

        _frames = frames;
        _rendering = false;
        _stopping = false;
        _failure = null;
        _rendered = 0;
        _taken = 0;
        _thread = new Thread(Run) { IsBackground = true, Name = "Denice frames" };
        _thread.Start();
    }

    /// <inheritdoc />
    public void Close()
    {
        if (_thread is not { } thread)
        {
            return;
        }

        _stopping = true;
        if (Thread.CurrentThread != thread)
        {
            thread.Join();
        }

        _thread = null;
        _frames = null;
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <inheritdoc />
    public void StartFrames(Func<IVideoEncoder>? encoders) => Invoke(() =>
    {
        Frames.Start(encoders);
        _ = Interlocked.Increment(ref _rendered);
        _rendering = true;
    });

    /// <inheritdoc />
    public void StopRendering() => Invoke(() => _rendering = false);

    /// <inheritdoc />
    public void Invoke(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(_stopping || _thread is null, this);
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

    /// <inheritdoc />
    public void Every(Action pass) => _every = pass ?? throw new ArgumentNullException(nameof(pass));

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
                    if (Frames.Render())
                    {
                        _ = Interlocked.Increment(ref _rendered);
                    }
                }
                catch (Exception error) when (Fail(error))
                {
                    _rendering = false;
                }
            }

            Task.Delay(PumpInterval, ServiceLookup.Get<TimeProvider>()).GetAwaiter().GetResult();
        }

        RunWork();

        // The draw context is bound to this thread from the first frame; it is released here, its last use.
        Frames.EndDrawing();
    }

    /// <summary>
    /// Runs the posted and invoked work; while rendering, the frames count each piece's time toward the interval before
    /// their next frame, so a frame the work held back shows it in the statistics.
    /// </summary>
    private void RunWork()
    {
        try
        {
            _every?.Invoke();
        }
        catch (Exception error) when (Fail(error))
        {
            // Rethrown on the main thread.
        }

        while (_work.TryDequeue(out Action? work))
        {
            bool rendering = _rendering;
            TimeProvider clock = ServiceLookup.Get<TimeProvider>();
            long started = clock.GetTimestamp();
            work();
            if (rendering)
            {
                Frames.PostedWorkRan(clock.GetElapsedTime(started));
            }
        }
    }
}
