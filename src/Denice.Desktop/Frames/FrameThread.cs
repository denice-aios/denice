// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Recording;

namespace Denice.Desktop.Frames;

/// <summary>
/// The frames thread: it starts the run's frames and recording, then renders every 60 Hz slot (<see cref="DesktopFrames"/>)
/// on its own, so the window keeps drawing while the desktop's main thread is busy, such as while the browser starts; the
/// agreed start order is unchanged. Tim agreed: draw frames on their own render thread. The recording stays on this one
/// thread (its rule): the main thread hands it the recording's work, waiting for it (<see cref="Invoke"/>) or not
/// (<see cref="Post"/>, the browser's audio), and a failure here ends the run there (<see cref="ThrowIfFailed"/>). The main
/// thread asks the browser for its frames on the frame clock's own schedule, never waiting for this thread's frames. The
/// thread runs at the OS's display level (<see cref="IDisplayThreadPriority"/>) and waits between its checks on the kernel
/// itself (<see cref="IThreadWait"/>), woken at once by work handed to it.
/// </summary>
internal sealed class FrameThread : IFrameRunner
{
    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(1);
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly ManualResetEventSlim _wake = new();
    private DesktopFrames? _frames;
    private Thread? _thread;
    private volatile bool _rendering;
    private volatile bool _stopping;
    private volatile ExceptionDispatchInfo? _failure;
    private volatile Action? _every;
    private bool _disposed;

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
        _wake.Reset();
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
        _wake.Set();
        if (Thread.CurrentThread != thread)
        {
            thread.Join();
        }

        _thread = null;
        _frames = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Close();
        _wake.Dispose();
        _disposed = true;
    }

    /// <inheritdoc />
    public void StartFrames(Func<IVideoEncoder>? encoders) => Invoke(() =>
    {
        Frames.Start(encoders);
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
        Enqueue(() =>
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
        Enqueue(() =>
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
    public void Tick()
    {
        // This thread renders on its own; the main thread's tick has nothing to hand it.
    }

    /// <inheritdoc />
    public void ThrowIfFailed() => _failure?.Throw();

    /// <inheritdoc />
    public void Every(Action pass) => _every = pass ?? throw new ArgumentNullException(nameof(pass));

    // Queues work and wakes the thread for it.
    private void Enqueue(Action work)
    {
        _work.Enqueue(work);
        _wake.Set();
    }

    private bool Fail(Exception error)
    {
        _ = Interlocked.CompareExchange(ref _failure, ExceptionDispatchInfo.Capture(error), null);
        return true;
    }

    private void Run()
    {
        ServiceLookup.Get<IConsole>().WriteLine("frames thread scheduling: " + ServiceLookup.Get<IDisplayThreadPriority>().SetCallingThreadToDisplayLevel());
        while (!_stopping)
        {
            RunWork();
            if (_rendering)
            {
                try
                {
                    _ = Frames.Render();
                }
                catch (Exception error) when (Fail(error))
                {
                    _rendering = false;
                }
            }

            // Work queued after this reset sets the signal again; work queued before it is run by the next RunWork.
            ServiceLookup.Get<IThreadWait>().Wait(_wake, PumpInterval);
            _wake.Reset();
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
