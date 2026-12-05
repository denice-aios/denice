// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>
/// The macOS hardware H.264/AAC MP4 encoder for the shared <see cref="RecordingPipeline"/>: one AVFoundation writer
/// (<see cref="IVideoWriter"/>) with its AAC input. Its own parts are only what differs on macOS: a frame is captured by
/// copying the presented GPU frame into a pixel buffer from the writer's pool; readiness is the video input's readiness
/// and a pool buffer below the pool's allocation threshold (-6689 is backpressure, reserved for the next frame); frame
/// times are <c>CMTime</c> fractions; and an empty recording is cancelled, which removes its output. The writer, its
/// pixel buffers and its AAC input are plain state; every call on them goes through the registered hardware services.
/// </summary>
internal sealed class MacVideoEncoder : IVideoEncoder
{
    /// <summary>The Core Video status for a pool that would exceed its allocation threshold (real-time backpressure).</summary>
    internal const int AllocationThresholdExceeded = -6689;

    private readonly string _destination;
    private readonly Action<PixelBufferState> _capture;
    private readonly VideoWriterState _writer;
    private readonly RecordedAudioState _audio;
    private PixelBufferState? _reserved;
    private PixelBufferState? _held;
    private int _poolFailure;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacVideoEncoder"/> class: creates and starts an H.264/AAC MP4 writer on
    /// the hardware encoder; an existing output causes an error. Made only in the assembly's Register method.
    /// </summary>
    /// <param name="path">The destination file.</param>
    /// <param name="width">The fixed recording width.</param>
    /// <param name="height">The fixed recording height.</param>
    /// <param name="capture">Copies the presented frame into an encoder pixel buffer.</param>
    internal MacVideoEncoder(string path, int width, int height, Action<PixelBufferState> capture)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(capture);
        _destination = path;
        _capture = capture;
        IVideoWriter writer = ServiceLookup.Get<IVideoWriter>();
        _writer = writer.Open(path, width, height);
        try
        {
            _audio = RecordedAudio.Open(_writer);
        }
        catch
        {
            _writer.Dispose();
            throw;
        }

        if (!writer.Start(_writer, FrameClock.DefaultFramesPerSecond))
        {
            RecordingException error = WriterError("Cannot start MP4 recording");
            Dispose();
            throw error;
        }
    }

    /// <inheritdoc />
    public string Name => "AVFoundation H.264";

    /// <inheritdoc />
    public IAudioTrackInput Audio => ServiceLookup.Get<RecordedAudioMaker>()(_audio);

    /// <inheritdoc />
    public bool IsReadyForVideo
    {
        get
        {
            IVideoWriter writer = ServiceLookup.Get<IVideoWriter>();
            return writer.IsWriting(_writer) && writer.IsReadyForVideo(_writer) && Reserve();
        }
    }

    /// <inheritdoc />
    public void ThrowIfFailed()
    {
        if (_poolFailure != 0)
        {
            throw new RecordingException($"Cannot allocate recording pixel buffer: {_poolFailure}.");
        }

        if (!ServiceLookup.Get<IVideoWriter>().IsWriting(_writer))
        {
            throw WriterError("Recording encoder stopped");
        }
    }

    /// <inheritdoc />
    public void CaptureAndSubmit(long frameIndex, int fps)
    {
        if (!Reserve())
        {
            ThrowIfFailed();
            throw new RecordingException("The video encoder's pixel buffer pool had no buffer for the frame.");
        }

        PixelBufferState buffer = _reserved!;
        _reserved = null;
        try
        {
            _capture(buffer);
            Append(buffer, frameIndex, fps);
        }
        catch (IOException exception)
        {
            buffer.Dispose();
            if (exception is RecordingException)
            {
                throw;
            }

            throw new RecordingException(exception.Message, exception);
        }

        // The encoder holds its own reference to every buffer it accepted; this one stays the held frame.
        _held?.Dispose();
        _held = buffer;
    }

    /// <inheritdoc />
    public void SubmitHeld(long frameIndex, int fps) =>
        Append(_held ?? throw new RecordingException("No captured frame is held."), frameIndex, fps);

    /// <inheritdoc />
    public void EndVideo() => ServiceLookup.Get<IVideoWriter>().FinishVideo(_writer);

    /// <inheritdoc />
    public bool FinishWriting() =>
        ServiceLookup.Get<IVideoWriter>().FinishWriting(_writer) ? true : throw WriterError("Cannot finalize recording; recoverable fragments remain at " + _destination);

    /// <inheritdoc />
    public void Cancel() => ServiceLookup.Get<IVideoWriter>().CancelWriting(_writer);

    /// <summary>Releases the held and reserved buffers, the AAC input and the writer.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _reserved?.Dispose();
        _held?.Dispose();
        _audio.Dispose();
        _writer.Dispose();
    }

    private bool Reserve()
    {
        if (_reserved is not null)
        {
            return true;
        }

        int status = ServiceLookup.Get<IVideoWriter>().TryCreatePixelBuffer(_writer, out PixelBufferState? buffer);
        if (status == 0 && buffer is not null)
        {
            _reserved = buffer;
            return true;
        }

        buffer?.Dispose();
        if (status != AllocationThresholdExceeded)
        {
            // Any other pool status is a failure, which ThrowIfFailed reports.
            _poolFailure = status;
        }

        return false;
    }

    private void Append(PixelBufferState buffer, long frameIndex, int fps)
    {
        if (!ServiceLookup.Get<IVideoWriter>().Append(_writer, buffer, frameIndex, fps))
        {
            throw WriterError("Cannot append recording frame");
        }
    }

    private RecordingException WriterError(string message) => new($"{message}: {ServiceLookup.Get<IVideoWriter>().ErrorDescription(_writer)}");
}
