// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;

namespace Denice.Desktop.Recording;

/// <summary>
/// The one recording pipeline every desktop drives, over its OS's <see cref="IVideoEncoder"/>. It holds every recording
/// rule once: increasing frame times on the run's <see cref="FrameClock"/>; each new frame goes to the encoder at its own
/// slot's time, and a missed slot or a frame the busy encoder cannot take (dropped and counted) adds no copy: the previous
/// frame stays on screen longer (variable frame timing, Tim's decision 3B: "I aggree with all the recomendations"), but
/// neither a new frame nor any audio goes past one slot under a movie fragment after the last video sample
/// (<see cref="LongestFrameSlots"/>) until the frame on screen is submitted once more at that slot, after every pending
/// capture (Tim: "I would argue even before a second (like .9xx or something)"); each
/// captured frame's GPU copy is submitted without waiting and the frame waits in an ordered pending list, handed to the
/// encoder once its copy has finished, and at finish the list drains, waiting with no lock held, failing when a copy has
/// not finished in five seconds (frame-ownership design, approved by Tim on 2026-12-05); the audio track's silence, drain
/// and end;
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

    /// <summary>The most drop streaks the drop trace keeps.</summary>
    internal const int MaximumDropTraceLines = 20;

    /// <summary>
    /// The MP4 movie fragment interval, in seconds: the macOS writer closes a fragment this often (MacVideoEncoder passes it
    /// to the writer). Audio written more than a fragment past the last video sample's start fails AVAssetWriter's next
    /// video append with AVFoundationErrorDomain -11800 / OSStatus -16341 (CI runs 47570994146 and 47576920425: real and
    /// silent audio across a pause of 1.033 s or more), while a 10 s video sample with no audio across it finalizes.
    /// </summary>
    internal const int MovieFragmentSeconds = 1;

    /// <summary>The longest wait for the encoder's worker to finalize the MP4.</summary>
    internal static readonly TimeSpan FinalizationTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The longest wait at finish for a pending capture's GPU copy.</summary>
    internal static readonly TimeSpan PendingCopyTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan PendingPoll = TimeSpan.FromMilliseconds(1);

    private readonly List<string> _dropTrace = [];
    private readonly Queue<long> _pending = new();
    private bool _attached;
    private FrameClock? _frames;
    private RecordingAudioTimeline? _timeline;
    private AudioTrack? _audio;
    private Action<string>? _showTitle;
    private Thread? _thread;
    private long _lastFrame = -1;
    private long _lastSlot = -1;
    private long _lastRequestedFrame = -1;
    private bool _accepting;
    private bool _videoEnded;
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

    /// <summary>Gets the frames the encoder accepted: every frame that reached the video.</summary>
    internal long AcceptedFrames { get; private set; }

    /// <summary>Gets the copies of the frame on screen, each submitted <see cref="LongestFrameSlots"/> after the last video sample, so the audio and the next frame stay within a movie fragment of the video.</summary>
    internal long HeldCopies { get; private set; }

    /// <summary>Gets the frames dropped because the encoder was busy (backpressure).</summary>
    internal long DroppedFrames { get; private set; }

    /// <summary>Gets the total time spent capturing and submitting new frames, in milliseconds.</summary>
    internal double CaptureMilliseconds { get; private set; }

    /// <summary>
    /// Gets the recording's drop trace: one read-only snapshot when each run of dropped frames starts (the encoder was busy),
    /// at the dropped frame's time, showing how far the video and the audio track had got, so a frozen stretch of the video
    /// can be traced to what held the encoder; at most <see cref="MaximumDropTraceLines"/> lines.
    /// </summary>
    internal IReadOnlyList<string> DropTrace => _dropTrace;

    private int Fps => _frames!.FramesPerSecond;

    private bool CanRecord => _attached && _accepting && RecordingError is null;

    /// <summary>
    /// Gets the most slots the audio or a new frame may lead the last video sample's start by: one slot under
    /// <see cref="MovieFragmentSeconds"/> (59 at 60 fps, 0.983 s).
    /// </summary>
    /// <param name="fps">The frame rate.</param>
    /// <returns>The slots.</returns>
    internal static long LongestFrameSlots(int fps) => ((long)MovieFragmentSeconds * fps) - 1;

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
        HeldCopies = 0;
        DroppedFrames = 0;
        CaptureMilliseconds = 0;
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
        _audio = AudioTrack.Create(VideoReaches);
        _showTitle = showTitle;
        _lastFrame = -1;
        _lastSlot = -1;
        _videoEnded = false;
        _lastRequestedFrame = -1;
        EncoderName = encoder.Name;
        _attached = true;
        _accepting = true;
        return frames;
    }

    /// <summary>
    /// Submits the presented frame at its slot while the recording takes frames and has no failure; the slots since the last
    /// accepted frame are that frame's time on screen. A frame the busy encoder cannot take is dropped. A failure after the first accepted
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
    /// Finalizes the attached recording and releases it: the audio track is extended with silence to the end of the last
    /// frame slot, the video ends after its last accepted frame, the audio track ends, and the encoder finalizes on a worker. A failure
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

            DrainPending(encoder);
            _audio!.AdvanceSilenceTo(RecordingAudioTimeline.FrameSamplePosition(_lastRequestedFrame + 1, Fps));
            _videoEnded = true;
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

        // Backpressure drops this frame and keeps its time gap: the last accepted frame stays on screen through it. So does a
        // copy that already reached this frame's slot, and a copy that cannot be made yet.
        if (frameIndex <= _lastSlot || !VideoReaches(RecordingAudioTimeline.FrameSamplePosition(frameIndex, Fps)) || !IsReady(encoder))
        {
            if (!_dropping && _dropTrace.Count < MaximumDropTraceLines)
            {
                _dropTrace.Add(DescribeState("drop", TimeSpan.FromSeconds((double)frameIndex / Fps), encoder));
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
        _pending.Enqueue(frameIndex);
        _lastFrame = frameIndex;
        _lastSlot = frameIndex;
        AcceptedFrames++;
    }

    // Submits the frame on screen once more LongestFrameSlots after the last video sample, as often as it takes for the video
    // to reach within that of the sample position; false while a copy cannot be made: a capture is still pending (the copy
    // must follow it) or the encoder cannot take it. Audio and new frames are written only once it is true. Before the first
    // frame and after the video ends there is nothing to copy.
    private bool VideoReaches(long samplePosition)
    {
        if (_lastSlot < 0 || _videoEnded)
        {
            return true;
        }

        IVideoEncoder encoder = ServiceLookup.Get<IVideoEncoder>();
        long longest = LongestFrameSlots(Fps);
        while (samplePosition > RecordingAudioTimeline.FrameSamplePosition(_lastSlot + longest, Fps))
        {
            if (!HandOver(encoder) || !encoder.IsReadyForVideo)
            {
                return false;
            }

            _lastSlot += longest;
            encoder.SubmitHeld(_lastSlot, Fps);
            HeldCopies++;
        }

        return true;
    }

    /// <summary>
    /// Hands the encoder every pending capture whose GPU copy has finished, oldest first, so the order is kept; checks
    /// without waiting.
    /// </summary>
    /// <returns><see langword="true"/> when no capture is pending.</returns>
    private bool HandOver(IVideoEncoder encoder)
    {
        while (_pending.TryPeek(out long frameIndex))
        {
            if (!encoder.IsCaptured(frameIndex))
            {
                return false;
            }

            long started = ServiceLookup.Get<TimeProvider>().GetTimestamp();
            encoder.Submit(frameIndex, Fps);
            CaptureMilliseconds += ServiceLookup.Get<TimeProvider>().GetElapsedTime(started).TotalMilliseconds;
            _ = _pending.Dequeue();
        }

        return true;
    }

    /// <summary>
    /// Hands over the captures still pending at finish, polling their copies with no lock held while the audio track keeps
    /// draining; a copy the GPU has not finished within <see cref="PendingCopyTimeout"/> fails the recording.
    /// </summary>
    private void DrainPending(IVideoEncoder encoder)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long started = clock.GetTimestamp();
        while (!HandOver(encoder))
        {
            if (clock.GetElapsedTime(started) > PendingCopyTimeout)
            {
                throw new RecordingException(string.Create(CultureInfo.InvariantCulture, $"The GPU did not finish the recording's copy of frame {_pending.Peek()} within {PendingCopyTimeout.TotalSeconds:0} s. {DescribeState("pending copies", clock.GetElapsedTime(started), encoder)}"));
            }

            _audio!.Drain();
            Task.Delay(PendingPoll, clock).GetAwaiter().GetResult();
        }
    }

    // One read-only snapshot of the recording: figures and readiness only, so it changes no submission or wait.
    private string DescribeState(string label, TimeSpan elapsed, IVideoEncoder encoder) =>
        string.Create(CultureInfo.InvariantCulture, $"{Snapshot(label, elapsed)}: video submitted={_lastRequestedFrame + 1}, accepted={AcceptedFrames}, last accepted frame={_lastFrame} at {(double)_lastFrame / Fps:F3} s, held copies={HeldCopies}, pending copies={_pending.Count}, dropped={DroppedFrames}, video ready={encoder.IsReadyForVideo} ({encoder.Readiness}); {_audio!.DescribeState()}");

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
}
