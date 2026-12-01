// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>
/// The macOS hardware H.264/AAC MP4 encoder for the shared <see cref="RecordingPipeline"/>: one AVFoundation writer
/// (<see cref="IVideoWriter"/>) with its AAC input. Its own parts are only what differs on macOS: a frame is captured by
/// copying the presented GPU frame into a pixel buffer from the writer's pool; readiness is the video input's readiness
/// and a pool buffer below the pool's allocation threshold (-6689 is backpressure, reserved for the next frame); frame
/// times are <c>CMTime</c> fractions; and an empty recording is cancelled, which removes its output.
/// </summary>
internal sealed class MacVideoEncoder : IVideoEncoder
{
    /// <summary>The Core Video status for a pool that would exceed its allocation threshold (real-time backpressure).</summary>
    internal const int AllocationThresholdExceeded = -6689;

    private readonly string _destination;
    private readonly Action<IPixelBuffer> _capture;
    private IVideoWriter? _writer;
    private IEncodedAudioInput? _audio;
    private IPixelBuffer? _reserved;
    private IPixelBuffer? _held;
    private int _poolFailure;
    private bool _disposed;

    private MacVideoEncoder(string destination, Action<IPixelBuffer> capture)
    {
        _destination = destination;
        _capture = capture;
    }

    /// <inheritdoc />
    public string Name => "AVFoundation H.264";

    /// <inheritdoc />
    public IAudioTrackInput Audio => _audio!;

    /// <inheritdoc />
    public bool IsReadyForVideo => Writer.IsWriting && Writer.IsReadyForVideo && Reserve();

    private IVideoWriter Writer => _writer!;

    /// <inheritdoc />
    public void ThrowIfFailed()
    {
        if (_poolFailure != 0)
        {
            throw new RecordingException($"Cannot allocate recording pixel buffer: {_poolFailure}.");
        }

        if (!Writer.IsWriting)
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

        IPixelBuffer buffer = _reserved!;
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
    public void EndVideo() => Writer.FinishVideo();

    /// <inheritdoc />
    public bool FinishWriting() =>
        Writer.FinishWriting() ? true : throw WriterError("Cannot finalize recording; recoverable fragments remain at " + _destination);

    /// <inheritdoc />
    public void Cancel() => Writer.CancelWriting();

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
        _audio?.Dispose();
        _writer?.Dispose();
    }

    /// <summary>Creates and starts an H.264/AAC MP4 writer on the hardware encoder; an existing output causes an error.</summary>
    /// <param name="path">The destination file.</param>
    /// <param name="width">The fixed recording width.</param>
    /// <param name="height">The fixed recording height.</param>
    /// <param name="capture">Copies the presented frame into an encoder pixel buffer.</param>
    /// <returns>The started encoder.</returns>
    internal static MacVideoEncoder Create(string path, int width, int height, Action<IPixelBuffer> capture) =>
        Create(path, width, height, capture, VideoWriter.Create, RecordedAudio.Create);

    /// <summary>Creates and starts the encoder over the given writer parts.</summary>
    /// <param name="path">The destination file.</param>
    /// <param name="width">The fixed recording width.</param>
    /// <param name="height">The fixed recording height.</param>
    /// <param name="capture">Copies the presented frame into an encoder pixel buffer.</param>
    /// <param name="writers">Creates the video writer for the destination and size.</param>
    /// <param name="audioInputs">Creates the AAC input on the writer before writing starts.</param>
    /// <returns>The started encoder.</returns>
    internal static MacVideoEncoder Create(string path, int width, int height, Action<IPixelBuffer> capture, Func<string, int, int, IVideoWriter> writers, Func<IVideoWriter, IEncodedAudioInput> audioInputs)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(writers);
        ArgumentNullException.ThrowIfNull(audioInputs);
        var encoder = new MacVideoEncoder(path, capture);
        try
        {
            encoder._writer = writers(path, width, height);
            encoder._audio = audioInputs(encoder._writer);
            if (!encoder._writer.Start(FrameClock.DefaultFramesPerSecond))
            {
                throw encoder.WriterError("Cannot start MP4 recording");
            }

            return encoder;
        }
        catch
        {
            encoder.Dispose();
            throw;
        }
    }

    private bool Reserve()
    {
        if (_reserved is not null)
        {
            return true;
        }

        int status = Writer.TryCreatePixelBuffer(out IPixelBuffer? buffer);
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

    private void Append(IPixelBuffer buffer, long frameIndex, int fps)
    {
        if (!Writer.Append(buffer, frameIndex, fps))
        {
            throw WriterError("Cannot append recording frame");
        }
    }

    private RecordingException WriterError(string message) => new($"{message}: {Writer.ErrorDescription}");
}
