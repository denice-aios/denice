// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;

namespace Denice.Desktop.Recording;

/// <summary>
/// The one recording pipeline every desktop drives, over its OS's <see cref="IVideoEncoder"/>. It holds every recording
/// rule once: increasing frame times on the run's <see cref="FrameClock"/>; each captured frame's GPU copy is submitted
/// without waiting and the frame waits in an ordered pending list, handed to the encoder once the copy has finished; a
/// frame the busy encoder cannot take is dropped and counted, and its time gap kept; the held frame fills missed slots, at most eight per submission while the
/// encoder is ready, and the rest by a drain at finish that waits while the encoder keeps taking them and fails once it
/// has taken none for five seconds (traced); the audio track's silence, drain and end;
/// finalization on a worker under one thirty-second timeout, with the encoder released only after the worker returns; an
/// empty recording is cancelled with one <see cref="NoVideoFrames"/> failure; a failure before the first accepted frame is
/// a recording-start failure and after it the run's recording error, shown in the window title; and every call stays on
/// the thread that started the recording. Each desktop's browser audio sink forwards here (the audio half of this class).
/// </summary>
internal sealed partial class RecordingPipeline
{
    /// <summary>The start failure of a recording whose encoder accepted no video frame by the end of the run.</summary>
    internal const string NoVideoFrames = "Recording could not start: the encoder accepted no video frames.";

    /// <summary>The window title that shows the recording error, which follows it.</summary>
    internal const string FailedTitle = "DENICE — Recording failed: ";

    /// <summary>The held frames submitted at most with one new frame.</summary>
    internal const int MaximumHeldFramesPerSubmission = 8;

    /// <summary>The most drop streaks the drop trace keeps.</summary>
    internal const int MaximumDropTraceLines = 20;

    /// <summary>
    /// The longest the drain at finish waits while the encoder takes no held frame. An encoder slower than the frame rate
    /// (software H.264 on the Intel runners) ends a run with a backlog that grows with the run's length, so the drain is
    /// bounded by the encoder stopping, not by the backlog's size.
    /// </summary>
    internal static readonly TimeSpan HeldFrameStallTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The interval of the held-frame drain's trace while it waits.</summary>
    internal static readonly TimeSpan DrainTraceInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>The longest wait for the encoder's worker to finalize the MP4.</summary>
    internal static readonly TimeSpan FinalizationTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan DrainPoll = TimeSpan.FromMilliseconds(1);
    private readonly List<string> _dropTrace = [];
    private readonly Queue<PendingFrame> _pending = new();
    private bool _attached;
    private FrameClock? _frames;
    private RecordingAudioTimeline? _timeline;
    private AudioTrack? _audio;
    private Action<string>? _showTitle;
    private Thread? _thread;
    private long _lastFrame = -1;
    private long _lastRequestedFrame = -1;
    private bool _accepting;
    private bool _dropping;

    private RecordingPipeline()
    {
    }

    /// <summary>Gets the run's recording failure, if any; the first one is kept.</summary>
    internal string? RecordingError { get; private set; }

    /// <summary>Gets a value indicating whether a recording is attached and still takes frames and audio.</summary>
    internal bool IsRecording => _attached && _accepting;

    /// <summary>Gets the encoder the run's recording used, or <see langword="null"/> without a recording.</summary>
    internal string? EncoderName { get; private set; }

    /// <summary>Gets the newly captured frames the encoder accepted.</summary>
    internal long AcceptedFrames { get; private set; }

    /// <summary>Gets the frames the encoder accepted including held copies.</summary>
    internal long EncodedFrames { get; private set; }

    /// <summary>Gets the frames dropped because the encoder was busy (backpressure).</summary>
    internal long DroppedFrames { get; private set; }

    /// <summary>Gets the total time spent capturing and submitting new frames, in milliseconds.</summary>
    internal double CaptureMilliseconds { get; private set; }

    /// <summary>Gets the total time spent submitting held frames, in milliseconds.</summary>
    internal double HeldMilliseconds { get; private set; }

    /// <summary>
    /// Gets the latest held-frame drain's trace, one line per reading: the state at drain start (S0), every 250 ms while the
    /// drain waits on the encoder, and when it drained or when the encoder had taken no held frame for five seconds (S1).
    /// Each line is a read-only snapshot;
    /// <see langword="null"/> until a finish drains.
    /// </summary>
    internal string? LastDrainTrace { get; private set; }

    /// <summary>
    /// Gets the recording's drop trace: one read-only snapshot when each run of dropped frames starts (the encoder was busy),
    /// at the dropped frame's time, showing how far the video and the audio track had got, so a frozen stretch of the video
    /// can be traced to what held the encoder; at most <see cref="MaximumDropTraceLines"/> lines.
    /// </summary>
    internal IReadOnlyList<string> DropTrace => _dropTrace;

    private int Fps => _frames!.FramesPerSecond;

    private bool CanRecord => _attached && _accepting && RecordingError is null;

    /// <summary>Creates the desktop's pipeline, with no recording attached.</summary>
    /// <returns>The pipeline.</returns>
    internal static RecordingPipeline Create() => new();

    /// <summary>Clears the failures and counters at the start of a run.</summary>
    /// <exception cref="InvalidOperationException">A prior recording is still attached.</exception>
    internal void Reset()
    {
        if (_attached)
        {
            throw new InvalidOperationException("A prior recording has not finished.");
        }

        RecordingError = null;
        Volatile.Write(ref _audioError, null);
        EncoderName = null;
        AcceptedFrames = 0;
        EncodedFrames = 0;
        DroppedFrames = 0;
        CaptureMilliseconds = 0;
        HeldMilliseconds = 0;
        LastDrainTrace = null;
        _dropTrace.Clear();
        _pending.Clear();
        _dropping = false;
    }

    /// <summary>
    /// Starts the run's frame timeline and, for a recording, the encoder, which the pipeline then owns, before the browser
    /// starts. The timeline's origin follows the encoder's start, so frame 0 is the recording's first video frame and audio
    /// sample. The calling thread becomes the recording's thread.
    /// </summary>
    /// <param name="encoders">Starts the registered encoder and returns it, or <see langword="null"/> for a run without a recording.</param>
    /// <param name="showTitle">Shows a window title: <see cref="FailedTitle"/> and the recording error, once, when it is first kept.</param>
    /// <param name="framesPerSecond">The frame slots per second.</param>
    /// <returns>The run's frame timeline.</returns>
    internal FrameClock Start(Func<IVideoEncoder>? encoders, Action<string> showTitle, int framesPerSecond = FrameClock.DefaultFramesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(showTitle);
        if (_attached)
        {
            throw new InvalidOperationException("A recording is already attached.");
        }

        IVideoEncoder? encoder = encoders?.Invoke();
        FrameClock frames = FrameClock.Start(framesPerSecond);
        if (encoder is null)
        {
            return frames;
        }

        _thread = Thread.CurrentThread;
        _frames = frames;
        _timeline = RecordingAudioTimeline.Create(() => frames.OriginTimestamp);
        _audio = AudioTrack.Create();
        _showTitle = showTitle;
        _lastFrame = -1;
        _lastRequestedFrame = -1;
        EncoderName = encoder.Name;
        _attached = true;
        _accepting = true;
        return frames;
    }

    /// <summary>
    /// Submits the presented frame at its slot while the recording takes frames and has no failure. Missed slots are
    /// filled with the held frame first; a frame the busy encoder cannot take is dropped. A failure after the first accepted
    /// frame becomes the recording error and the run continues without recording; before it, it is a start failure.
    /// </summary>
    /// <param name="frameIndex">The frame's slot on the run's <see cref="FrameClock"/>.</param>
    /// <exception cref="RecordingException">The encoder failed before it accepted a frame.</exception>
    internal void RecordFrame(long frameIndex)
    {
        if (!CanRecord)
        {
            return;
        }

        RequireThread();
        try
        {
            IVideoEncoder encoder = ServiceLookup.Get<IVideoEncoder>();
            _ = HandOver(encoder);
            SubmitFrame(encoder, frameIndex);
        }
        catch (IOException exception)
        {
            var failure = new RecordingException(WithTimeline(exception.Message), exception);
            if (AcceptedFrames == 0)
            {
                throw failure;
            }

            Fail(failure.Message);
        }
    }

    /// <summary>
    /// Submits what the audio track's input accepts, then reports whether the encoder takes a frame now. A muxer that
    /// interleaves the tracks (Linux mp4mux) takes video only as far as the audio reaches, so a caller that waits for the
    /// encoder must keep the audio moving, as <see cref="RecordFrame"/> does before it submits.
    /// </summary>
    /// <returns><see langword="true"/> when the recording takes frames and the encoder is ready for one.</returns>
    /// <exception cref="RecordingException">The encoder failed.</exception>
    internal bool IsReadyForFrame()
    {
        if (!CanRecord)
        {
            return false;
        }

        RequireThread();
        _audio!.Drain();
        return IsReady(ServiceLookup.Get<IVideoEncoder>());
    }

    /// <summary>
    /// Stops the recording taking frames and audio when the run's frames end, before the browser closes. A recording whose
    /// encoder accepted no frame is cancelled and released: a recording-start failure.
    /// </summary>
    /// <exception cref="RecordingException">The encoder accepted no video frame (<see cref="NoVideoFrames"/>).</exception>
    internal void StopIntake()
    {
        if (!_attached)
        {
            return;
        }

        IVideoEncoder encoder = ServiceLookup.Get<IVideoEncoder>();
        RequireThread();
        _accepting = false;
        if (AcceptedFrames > 0)
        {
            return;
        }

        try
        {
            encoder.Cancel();
        }
        catch (IOException exception)
        {
            throw new RecordingException(NoVideoFrames, exception);
        }
        finally
        {
            Release(encoder, worker: null);
        }

        throw new RecordingException(NoVideoFrames);
    }

    /// <summary>
    /// Finalizes the attached recording and releases it: the held frames drain, the video ends, the audio track is
    /// extended with silence to the end of the last frame and ends, and the encoder finalizes on a worker. A failure
    /// becomes the recording error unless one was already kept; the run's result is then a nonzero exit, not an exception.
    /// </summary>
    internal void Finish()
    {
        if (!_attached)
        {
            return;
        }

        IVideoEncoder encoder = ServiceLookup.Get<IVideoEncoder>();
        RequireThread();
        _accepting = false;
        Task<bool>? worker = null;
        try
        {
            if (AcceptedFrames == 0)
            {
                encoder.Cancel();
                Fail(NoVideoFrames);
                return;
            }

            // The audio track is extended to the end of the last frame before the held frames drain, and keeps draining
            // while they wait: a muxer that interleaves the tracks (Linux mp4mux) takes video only as far as audio reaches.
            _audio!.AdvanceSilenceTo(RecordingAudioTimeline.FrameSamplePosition(_lastRequestedFrame + 1, Fps));
            DrainHeldFrames(encoder);
            encoder.EndVideo();
            _audio.Finish();

            // The synchronous native finalization runs off the recording's thread, bounded by one timeout, on a thread of its
            // own: it can block for up to the timeout and beyond, and a blocked pool thread would starve the process's timers
            // and its application server meanwhile.
            worker = Task.Factory.StartNew(encoder.FinishWriting, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            AwaitFinalization(encoder, worker);
        }
        catch (IOException exception)
        {
            Fail(WithTimeline(exception.Message));
        }
        finally
        {
            Release(encoder, worker);
        }
    }

    private static bool IsReady(IVideoEncoder encoder)
    {
        if (encoder.IsReadyForVideo)
        {
            return true;
        }

        encoder.ThrowIfFailed();
        return false;
    }

    private static string Snapshot(string label, TimeSpan elapsed) =>
        string.Create(CultureInfo.InvariantCulture, $"{label} at {elapsed.TotalMilliseconds:F1} ms");

    private static void AwaitFinalization(IVideoEncoder encoder, Task<bool> worker)
    {
        bool finalized;
        try
        {
            finalized = worker.WaitAsync(FinalizationTimeout, ServiceLookup.Get<TimeProvider>(), CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (TimeoutException exception)
        {
            throw new RecordingException($"The video encoder ({encoder.Name}) did not finalize the recording within thirty seconds.", exception);
        }

        if (!finalized)
        {
            throw new RecordingException($"The video encoder ({encoder.Name}) could not finalize the recording.");
        }
    }

    private void SubmitFrame(IVideoEncoder encoder, long frameIndex)
    {
        if (frameIndex <= _lastRequestedFrame)
        {
            throw new ArgumentException("Recording timestamps must increase.", nameof(frameIndex));
        }

        _lastRequestedFrame = frameIndex;
        encoder.ThrowIfFailed();

        // While no browser stream is active the video's time is known silence; the track keeps pace with the video.
        if (!_timeline!.IsStreamActive)
        {
            _audio!.AdvanceSilenceTo(RecordingAudioTimeline.FrameSamplePosition(frameIndex, Fps));
        }

        _audio!.Drain();

        // Backpressure drops this frame and keeps its time gap; the held frame fills the gap later.
        if (!FillHeldFrames(encoder, frameIndex) || !IsReady(encoder))
        {
            if (!_dropping && _dropTrace.Count < MaximumDropTraceLines)
            {
                _dropTrace.Add(DescribeDrain("drop", TimeSpan.FromSeconds((double)frameIndex / Fps), encoder));
            }

            _dropping = true;
            DroppedFrames++;
            return;
        }

        _dropping = false;

        // The copy is submitted to the GPU without waiting; the frame waits in the pending list until it has finished.
        long started = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        encoder.Capture(frameIndex);
        CaptureMilliseconds += ServiceLookup.Get<TimeProvider>().GetElapsedTime(started).TotalMilliseconds;
        _pending.Enqueue(new PendingFrame(frameIndex, Held: false));
        _lastFrame = frameIndex;
        AcceptedFrames++;
    }

    /// <summary>One step of the drain at finish: the held frames still owed are queued, then the pending frames handed over.</summary>
    /// <returns><see langword="true"/> once every frame is queued and handed over.</returns>
    private bool DrainStep(IVideoEncoder encoder)
    {
        bool queued = FillHeldFrames(encoder, _lastRequestedFrame + 1);
        return HandOver(encoder) && queued;
    }

    /// <summary>
    /// Hands the encoder every pending frame whose GPU copy has finished, oldest first: a held frame waits behind the capture
    /// it repeats, and for the encoder to be ready, so the order is kept.
    /// </summary>
    /// <returns><see langword="true"/> when no frame is pending.</returns>
    private bool HandOver(IVideoEncoder encoder)
    {
        while (_pending.TryPeek(out PendingFrame next))
        {
            if (next.Held ? !IsReady(encoder) : !encoder.IsCaptured(next.FrameIndex))
            {
                return false;
            }

            long started = ServiceLookup.Get<TimeProvider>().GetTimestamp();
            if (next.Held)
            {
                encoder.SubmitHeld(next.FrameIndex, Fps);
                HeldMilliseconds += ServiceLookup.Get<TimeProvider>().GetElapsedTime(started).TotalMilliseconds;
            }
            else
            {
                encoder.Submit(next.FrameIndex, Fps);
                CaptureMilliseconds += ServiceLookup.Get<TimeProvider>().GetElapsedTime(started).TotalMilliseconds;
            }

            _ = _pending.Dequeue();
            EncodedFrames++;
        }

        return true;
    }

    private bool FillHeldFrames(IVideoEncoder encoder, long nextFrame)
    {
        int submitted = 0;
        while (AcceptedFrames > 0 && _lastFrame + 1 < nextFrame)
        {
            if (submitted == MaximumHeldFramesPerSubmission || !IsReady(encoder))
            {
                return false;
            }

            _pending.Enqueue(new PendingFrame(_lastFrame + 1, Held: true));
            _lastFrame++;
            submitted++;
        }

        return true;
    }

    private void DrainHeldFrames(IVideoEncoder encoder)
    {
        long started = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        List<string> trace = [DescribeDrain("S0 drain start", TimeSpan.Zero, encoder)];
        TimeSpan nextTrace = DrainTraceInterval;
        long encoded = EncodedFrames;
        TimeSpan progressed = TimeSpan.Zero;
        try
        {
            // The pending captures are handed over, waiting for the GPU with no lock held, and the held frames after them.
            while (!DrainStep(encoder))
            {
                _audio!.Drain();
                TimeSpan elapsed = ServiceLookup.Get<TimeProvider>().GetElapsedTime(started);
                if (EncodedFrames != encoded)
                {
                    encoded = EncodedFrames;
                    progressed = elapsed;
                }
                else if (elapsed - progressed > HeldFrameStallTimeout)
                {
                    trace.Add(DescribeDrain("S1 drain stalled", elapsed, encoder));
                    throw new RecordingException("The video encoder took no held frame for five seconds while the held frames drained. Drain trace:\n" + string.Join('\n', trace));
                }

                if (elapsed >= nextTrace)
                {
                    trace.Add(DescribeDrain("drain", elapsed, encoder));
                    while (nextTrace <= elapsed)
                    {
                        nextTrace += DrainTraceInterval;
                    }
                }

                Task.Delay(DrainPoll, ServiceLookup.Get<TimeProvider>()).GetAwaiter().GetResult();
            }

            trace.Add(DescribeDrain("drained", ServiceLookup.Get<TimeProvider>().GetElapsedTime(started), encoder));
        }
        finally
        {
            LastDrainTrace = string.Join('\n', trace);
        }
    }

    // One read-only snapshot of the drain: figures and readiness only, so it changes no submission or wait.
    private string DescribeDrain(string label, TimeSpan elapsed, IVideoEncoder encoder) =>
        string.Create(CultureInfo.InvariantCulture, $"{Snapshot(label, elapsed)}: video submitted={_lastRequestedFrame + 1}, accepted={AcceptedFrames}, encoded={EncodedFrames}, last encoded frame={_lastFrame} (ends {(double)(_lastFrame + 1) / Fps:F3} s), frames to drain={_lastRequestedFrame - _lastFrame}, pending={_pending.Count}, dropped={DroppedFrames}, video ready={encoder.IsReadyForVideo} ({encoder.Readiness}); {_audio!.DescribeState()}");

    private string WithTimeline(string message) =>
        string.Create(CultureInfo.InvariantCulture, $"{message.TrimEnd('.')}. {_timeline!.Describe()}.");

    private void Fail(string message)
    {
        if (RecordingError is not null)
        {
            return;
        }

        RecordingError = message;
        _showTitle?.Invoke(FailedTitle + message);
    }

    private void Release(IVideoEncoder encoder, Task<bool>? worker)
    {
        _attached = false;
        _accepting = false;
        _pending.Clear();
        _audio?.Clear();
        _audio = null;
        _showTitle = null;
        _thread = null;
        if (worker is { IsCompleted: false })
        {
            // The worker still owns the encoder: it is released once its native call returns.
            _ = worker.ContinueWith(
                completed =>
                {
                    _ = completed.Exception;
                    encoder.Close();
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return;
        }

        encoder.Close();
    }

    private void RequireThread()
    {
        if (_thread != Thread.CurrentThread)
        {
            throw new InvalidOperationException("The recording must stay on the thread that started it.");
        }
    }

    /// <summary>A frame waiting to be handed to the encoder: a capture whose GPU copy may still run, or a held repeat.</summary>
    /// <param name="FrameIndex">The frame's slot.</param>
    /// <param name="Held">Whether it repeats the last capture rather than being one.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct PendingFrame(long FrameIndex, bool Held);
}
