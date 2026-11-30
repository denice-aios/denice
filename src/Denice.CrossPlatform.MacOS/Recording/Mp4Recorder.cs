// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.CrossPlatform.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>
/// Records composed BGRA frames and the browser's audio with macOS's H.264/AAC MP4 encoder. It owns the recording's
/// decisions — increasing frame timestamps, real-time backpressure drops, held-frame fill, the bounded drains and the
/// finalization timeout — and reaches the encoder only through <see cref="IVideoWriter"/> and the AAC input, so the logic
/// runs against fakes on any machine.
/// </summary>
internal sealed class Mp4Recorder : IRecorderAudio, IDisposable
{
    /// <summary>The Core Video status for a pool that would exceed its allocation threshold (real-time backpressure).</summary>
    internal const int AllocationThresholdExceeded = -6689;

    private const int MaximumHeldFramesPerSubmission = 8;
    private static readonly TimeSpan HeldFrameDrainTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DrainTraceInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FinalizationTimeout = TimeSpan.FromSeconds(15);
    private readonly Lock _gate = new();
    private readonly string _destination;
    private readonly int _width;
    private readonly int _fps;
    private readonly TimeProvider _clock;
    private readonly RecordingAudioTimeline _audioTimeline;
    private IVideoWriter? _writer;
    private IEncodedAudioInput? _audioInput;
    private AudioTrack? _audio;
    private bool _finished;
    private long _lastFrame = -1;
    private long _lastRequestedFrame = -1;
    private IPixelBuffer? _previousPixelBuffer;
    private IPixelBuffer? _pendingPixelBuffer;
    private long _pendingFrame = -1;

    private Mp4Recorder(string destination, int width, int height, TimeProvider clock, int fps, Func<string, int, int, IVideoWriter> writers, Func<IVideoWriter, IEncodedAudioInput> audioInputs)
    {
        ArgumentException.ThrowIfNullOrEmpty(destination);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fps);
        _destination = destination;
        _width = width;
        _fps = fps;
        _clock = clock;
        _audioTimeline = RecordingAudioTimeline.Create(clock, () => OriginTimestamp);

        try
        {
            _writer = writers(destination, width, height);
            _audioInput = audioInputs(_writer);
            _audio = AudioTrack.Create(_audioInput, clock);
            if (!_writer.Start(fps))
            {
                throw WriterError("Cannot start MP4 recording");
            }

            OriginTimestamp = clock.GetTimestamp();
        }
        catch
        {
            Release();
            throw;
        }
    }

    /// <summary>Gets the monotonic origin shared by video, startup capture, and audio.</summary>
    internal long OriginTimestamp { get; }

    /// <summary>Gets the number of video frames accepted by the encoder.</summary>
    internal long FramesWritten { get; private set; }

    /// <summary>Gets encoded samples including held copies of the last captured image.</summary>
    internal long EncodedFrames { get; private set; }

    /// <summary>Gets the number of frames skipped because the fixed buffer pool was fully retained.</summary>
    internal long PoolBackpressureCount { get; private set; }

    /// <summary>
    /// Gets the latest held-frame drain's trace, one line per reading: the recorder's state at drain start (S0), every
    /// 250 ms while the drain waits on the encoder, and when it drained or at the five-second timeout (S1). Each line is a
    /// read-only snapshot; <see langword="null"/> until <see cref="Finish"/> drains.
    /// </summary>
    internal string? LastDrainTrace { get; private set; }

    private IVideoWriter Writer => _writer!;

    /// <summary>
    /// Releases the recorder. A recording that was never finished is abandoned: writing is cancelled and the writer released.
    /// A finished one has already released (or, while its native finalization still runs, will release) its writer. The
    /// held frames are owned by the recorder for its whole lifetime and are released here in every case; the encoder holds
    /// its own references to every buffer it accepted.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (!_finished)
            {
                _finished = true;
                Writer.CancelWriting();
                Release();
            }
        }

        _pendingPixelBuffer?.Dispose();
        _previousPixelBuffer?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public void BeginAudioStream()
    {
        lock (_gate)
        {
            _audioTimeline.BeginStream();
        }
    }

    /// <inheritdoc />
    public void EndAudioStream()
    {
        lock (_gate)
        {
            _audioTimeline.EndStream();
        }
    }

    /// <inheritdoc />
    public void AppendAudio(nint planarFloatPointers, int channels, int frames, int sampleRate, long ptsMilliseconds)
    {
        lock (_gate)
        {
            if (_finished || _audio is null)
            {
                return;
            }

            EnsureWriting();
            RecordingAudioTimeline.Placement placement = _audioTimeline.Place(ptsMilliseconds, frames, sampleRate, _audio.CommittedPosition);
            try
            {
                _audio.Append(planarFloatPointers, channels, frames, sampleRate, placement);
                _audioTimeline.Advance(placement.Position, frames);
            }
            catch (IOException exception)
            {
                throw WriterError($"{exception.Message} {RecordingAudioTimeline.DescribePacket(channels, frames, sampleRate, ptsMilliseconds, placement.Position)}");
            }
        }
    }

    /// <summary>Creates an H.264/AAC MP4 writer on the hardware encoder; an existing output causes an error.</summary>
    /// <param name="path">The destination file.</param>
    /// <param name="width">The fixed recording width.</param>
    /// <param name="height">The fixed recording height.</param>
    /// <param name="clock">The shared recording clock.</param>
    /// <param name="fps">The recording timestamp rate.</param>
    /// <returns>The active recorder.</returns>
    internal static Mp4Recorder Create(string path, int width, int height, TimeProvider clock, int fps = 60) =>
        Create(path, width, height, clock, fps, VideoWriter.Create, RecordedAudio.Create);

    /// <summary>Creates a recorder over the given encoder parts.</summary>
    /// <param name="path">The destination file.</param>
    /// <param name="width">The fixed recording width.</param>
    /// <param name="height">The fixed recording height.</param>
    /// <param name="clock">The shared recording clock.</param>
    /// <param name="fps">The recording timestamp rate.</param>
    /// <param name="writers">Creates the video writer for the destination and size.</param>
    /// <param name="audioInputs">Creates the AAC input on the writer before writing starts.</param>
    /// <returns>The active recorder.</returns>
    internal static Mp4Recorder Create(string path, int width, int height, TimeProvider clock, int fps, Func<string, int, int, IVideoWriter> writers, Func<IVideoWriter, IEncodedAudioInput> audioInputs)
    {
        ArgumentNullException.ThrowIfNull(writers);
        ArgumentNullException.ThrowIfNull(audioInputs);
        return new(path, width, height, clock, fps, writers, audioInputs);
    }

    /// <summary>Copies one completed BGRA scene into the encoder.</summary>
    /// <param name="bgra">The complete composed frame, valid throughout the call.</param>
    /// <param name="stride">Bytes between source rows.</param>
    /// <param name="frameIndex">The monotonic zero-based frame timestamp.</param>
    internal void AppendVideo(nint bgra, int stride, long frameIndex)
    {
        lock (_gate)
        {
            if (stride < checked(_width * 4) || bgra == 0)
            {
                throw new ArgumentException("Recording frames require complete BGRA rows.", nameof(bgra));
            }

            using IPixelBuffer? pixelBuffer = AcquireVideoBuffer(frameIndex);
            if (pixelBuffer is null)
            {
                return;
            }

            pixelBuffer.CopyFrom(bgra, stride);
            AppendVideoBuffer(pixelBuffer, frameIndex);
        }
    }

    /// <summary>Obtains an encoder-owned, Metal-compatible buffer for a completed GPU frame.</summary>
    /// <param name="frameIndex">The increasing recording timestamp.</param>
    /// <returns>An owned buffer, or <see langword="null"/> when the encoder applies backpressure.</returns>
    internal IPixelBuffer? AcquireVideoBuffer(long frameIndex)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_finished, this);
            if (frameIndex <= _lastRequestedFrame)
            {
                throw new ArgumentException("Recording timestamps must increase.", nameof(frameIndex));
            }

            _lastRequestedFrame = frameIndex;
            EnsureWriting();
            if (!_audioTimeline.IsStreamActive)
            {
                _audio?.AdvanceSilenceTo(RecordingAudioTimeline.FrameSamplePosition(frameIndex, _fps));
            }

            _audio?.Drain();

            // Real-time encoder backpressure drops this frame while preserving its time gap.
            return DrainPendingFrame() ? CreatePixelBuffer() : null;
        }
    }

    /// <summary>Submits a completed GPU buffer while retaining its own reference.</summary>
    /// <param name="pixelBuffer">The owned completed pixel buffer.</param>
    /// <param name="frameIndex">The timestamp supplied when acquiring the buffer.</param>
    internal void AppendVideoBuffer(IPixelBuffer pixelBuffer, long frameIndex)
    {
        ArgumentNullException.ThrowIfNull(pixelBuffer);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_finished, this);
            EnsureWriting();
            if (_pendingPixelBuffer is not null)
            {
                throw new InvalidOperationException("The preceding captured frame must drain before another buffer is submitted.");
            }

            _pendingPixelBuffer = pixelBuffer.Retain();
            _pendingFrame = frameIndex;
            _ = DrainPendingFrame();
        }
    }

    /// <summary>Finishes the tracks and flushes the MP4 before releasing the writer and its audio input; the held frames are released by <see cref="Dispose"/>, which must follow.</summary>
    internal void Finish()
    {
        lock (_gate)
        {
            if (_finished)
            {
                return;
            }

            _finished = true;
            Task<bool>? finalization = null;
            try
            {
                if (_lastFrame < 0 && _pendingPixelBuffer is null)
                {
                    Writer.CancelWriting();
                    throw new IOException("Recording contains no composed video frames.");
                }

                DrainHeldFrames();
                Writer.FinishVideo();
                _audio?.AdvanceSilenceTo(RecordingAudioTimeline.FrameSamplePosition(_lastRequestedFrame + 1, _fps));
                _audio?.Finish();

                // The synchronous native API must run off the application main thread.
                IVideoWriter writer = Writer;
                finalization = Task.Run(writer.FinishWriting);
                if (!finalization.WaitAsync(FinalizationTimeout, _clock, CancellationToken.None).GetAwaiter().GetResult())
                {
                    throw WriterError("Cannot finalize recording; recoverable fragments remain at " + _destination);
                }
            }
            catch (TimeoutException exception)
            {
                throw new IOException("MP4 finalization exceeded fifteen seconds; recoverable fragments remain at " + _destination, exception);
            }
            finally
            {
                if (finalization is { IsCompleted: false })
                {
                    // The worker still owns the writer and its inputs. Dispose only after its native call returns.
                    _ = finalization.ContinueWith(ReleaseAfterFinalization, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                else
                {
                    Release();
                }
            }
        }
    }

    private IPixelBuffer? CreatePixelBuffer()
    {
        int result = Writer.TryCreatePixelBuffer(out IPixelBuffer? pixelBuffer);
        if (result == 0 && pixelBuffer is not null)
        {
            return pixelBuffer;
        }

        pixelBuffer?.Dispose();
        if (result == AllocationThresholdExceeded)
        {
            PoolBackpressureCount++;
            return null;
        }

        throw new IOException($"Cannot allocate recording pixel buffer: {result}.");
    }

    private bool DrainPendingFrame()
    {
        if (_pendingPixelBuffer is null)
        {
            return true;
        }

        if (!FillHeldFrames(_pendingFrame) || !Writer.IsReadyForVideo)
        {
            return false;
        }

        SubmitPixelBuffer(_pendingPixelBuffer, _pendingFrame);
        _previousPixelBuffer?.Dispose();
        _previousPixelBuffer = _pendingPixelBuffer;
        _pendingPixelBuffer = null;
        _pendingFrame = -1;
        FramesWritten++;
        return true;
    }

    private void DrainHeldFrames()
    {
        long started = _clock.GetTimestamp();
        List<string> trace = [DescribeDrainState("S0 drain start", TimeSpan.Zero)];
        TimeSpan nextTrace = DrainTraceInterval;
        try
        {
            while (!DrainPendingFrame() || !FillHeldFrames(_lastRequestedFrame + 1))
            {
                EnsureWriting();
                TimeSpan elapsed = _clock.GetElapsedTime(started);
                if (elapsed > HeldFrameDrainTimeout)
                {
                    trace.Add(DescribeDrainState("S1 drain timeout", elapsed));
                    throw new IOException("The video encoder did not drain held frames within five seconds; recoverable fragments remain at " + _destination + ". Drain trace:\n" + string.Join('\n', trace));
                }

                if (elapsed >= nextTrace)
                {
                    trace.Add(DescribeDrainState("drain", elapsed));
                    while (nextTrace <= elapsed)
                    {
                        nextTrace += DrainTraceInterval;
                    }
                }

                Task.Delay(TimeSpan.FromMilliseconds(1), _clock).GetAwaiter().GetResult();
            }

            trace.Add(DescribeDrainState("drained", _clock.GetElapsedTime(started)));
        }
        finally
        {
            LastDrainTrace = string.Join('\n', trace);
        }
    }

    // One read-only snapshot of the drain: property reads only, so it changes no append, readiness action or wait.
    private string DescribeDrainState(string label, TimeSpan elapsed) =>
        string.Create(CultureInfo.InvariantCulture, $"{label} at {elapsed.TotalMilliseconds:F1} ms: video submitted={_lastRequestedFrame + 1}, accepted={FramesWritten}, encoded={EncodedFrames}, last encoded frame={_lastFrame} (ends {(double)(_lastFrame + 1) / _fps:F3} s), pending frame={_pendingFrame}, frames to drain={_lastRequestedFrame - _lastFrame}, pool backpressure={PoolBackpressureCount}, video ready={Writer.IsReadyForVideo}, writing={Writer.IsWriting}; {_audio?.DescribeState() ?? "no audio track"}");

    private bool FillHeldFrames(long nextFrame)
    {
        int submitted = 0;
        while (_previousPixelBuffer is not null && _lastFrame + 1 < nextFrame)
        {
            if (submitted == MaximumHeldFramesPerSubmission || !Writer.IsReadyForVideo)
            {
                return false;
            }

            SubmitPixelBuffer(_previousPixelBuffer, _lastFrame + 1);
            submitted++;
        }

        return true;
    }

    private void SubmitPixelBuffer(IPixelBuffer pixelBuffer, long frameIndex)
    {
        if (!Writer.Append(pixelBuffer, frameIndex, _fps))
        {
            throw WriterError("Cannot append recording frame");
        }

        _lastFrame = frameIndex;
        EncodedFrames++;
    }

    private void EnsureWriting()
    {
        if (!Writer.IsWriting)
        {
            throw WriterError("Recording encoder stopped");
        }
    }

    private IOException WriterError(string message) =>
        new($"{message}. {_audioTimeline.Describe()}: {Writer.ErrorDescription}");

    private void ReleaseAfterFinalization(Task<bool> completed)
    {
        _ = completed.Exception;
        Release();
    }

    private void Release()
    {
        _audio?.Clear();
        _audio = null;
        _audioInput?.Dispose();
        _audioInput = null;
        _writer?.Dispose();
        _writer = null;
    }
}
