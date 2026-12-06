// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>
/// The macOS hardware H.264/AAC MP4 encoder for the shared <see cref="RecordingPipeline"/>: one AVFoundation writer
/// (<see cref="IVideoWriter"/>) with its AAC input. Its own parts are only what differs on macOS: a frame is captured by
/// copying the drawn GPU frame into a pixel buffer from the writer's pool on the window's draw queue, without waiting, and
/// the capture has finished once the window's frame signal has passed its frame; readiness is the video input's readiness
/// and a pool buffer below the pool's allocation threshold (-6689 is backpressure, reserved for the next frame); frame
/// times are <c>CMTime</c> fractions; and an empty recording is cancelled, which removes its output. The writer, its
/// pixel buffers and its AAC input are plain state; every call on them goes through the registered hardware services. The
/// one registered encoder opens its writer in <see cref="Start"/> and releases it in <see cref="Close"/>, after which the
/// next recording starts it again; frames are copied from the registered window.
/// </summary>
internal sealed class MacVideoEncoder : IVideoEncoder
{
    /// <summary>The Core Video status for a pool that would exceed its allocation threshold (real-time backpressure).</summary>
    internal const int AllocationThresholdExceeded = -6689;

    private readonly Queue<(long Frame, PixelBufferState Buffer)> _captures = new();
    private string _destination = string.Empty;
    private SKSizeI _size;
    private VideoWriterState? _writer;
    private RecordedAudioState? _audio;
    private PixelBufferState? _reserved;
    private PixelBufferState? _held;
    private int _poolFailure;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacVideoEncoder"/> class, not yet started; nothing native exists until
    /// <see cref="Start"/>. Made only in the assembly's Register method.
    /// </summary>
    internal MacVideoEncoder()
    {
    }

    /// <inheritdoc />
    public string Name => "AVFoundation H.264";

    /// <inheritdoc />
    public IAudioTrackInput Audio => ServiceLookup.Get<RecordedAudioMaker>()(_audio ?? throw new InvalidOperationException("The video encoder has not started."));

    /// <inheritdoc />
    public bool IsReadyForVideo
    {
        get
        {
            IVideoWriter writer = ServiceLookup.Get<IVideoWriter>();
            return writer.IsWriting(Writer) && writer.IsReadyForVideo(Writer) && Reserve();
        }
    }

    private VideoWriterState Writer => _writer ?? throw new InvalidOperationException("The video encoder has not started.");

    /// <inheritdoc />
    public void Start(string path, SKSizeI size)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        int width = size.Width;
        int height = size.Height;
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "The recording size must be positive.");
        }

        if (_writer is not null)
        {
            throw new InvalidOperationException("The video encoder has already started.");
        }

        // An existing output causes an error.
        IVideoWriter writer = ServiceLookup.Get<IVideoWriter>();
        _destination = path;
        _size = size;
        _poolFailure = 0;
        _writer = writer.Open(path, width, height);
        try
        {
            _audio = RecordedAudio.Open(_writer);
            if (!writer.Start(_writer, FrameClock.DefaultFramesPerSecond))
            {
                throw WriterError("Cannot start MP4 recording");
            }
        }
        catch
        {
            Close();
            throw;
        }
    }

    /// <summary>Releases the held and reserved buffers, the AAC input and the writer; the next recording starts again.</summary>
    public void Close()
    {
        _reserved?.Dispose();
        _reserved = null;
        _held?.Dispose();
        _held = null;
        while (_captures.TryDequeue(out (long Frame, PixelBufferState Buffer) capture))
        {
            capture.Buffer.Dispose();
        }

        _audio?.Dispose();
        _audio = null;
        _writer?.Dispose();
        _writer = null;
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <inheritdoc />
    public void ThrowIfFailed()
    {
        if (_poolFailure != 0)
        {
            throw new RecordingException($"Cannot allocate recording pixel buffer: {_poolFailure}.");
        }

        if (!ServiceLookup.Get<IVideoWriter>().IsWriting(Writer))
        {
            throw WriterError("Recording encoder stopped");
        }
    }

    /// <inheritdoc />
    public void Capture(long frameIndex)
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
            MacGpuWindow window = ServiceLookup.Get<IDesktopWindow>() as MacGpuWindow ?? throw new RecordingException("The encoder captures the macOS window.");
            window.CopyRecordingFrame(buffer, _size);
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

        _captures.Enqueue((frameIndex, buffer));
    }

    /// <inheritdoc />
    /// <remarks>
    /// A finished copy also waits for the writer's input to take it: AVFoundation raises an exception .NET cannot catch when
    /// a frame is appended while the input is not ready for more media data. A writer that stopped is reported as its
    /// failure.
    /// </remarks>
    public bool IsCaptured(long frameIndex)
    {
        if (ServiceLookup.Get<IDesktopWindow>().CompletedFrames <= frameIndex)
        {
            return false;
        }

        ThrowIfFailed();
        return ServiceLookup.Get<IVideoWriter>().IsReadyForVideo(Writer);
    }

    /// <inheritdoc />
    public void Submit(long frameIndex, int fps)
    {
        if (!_captures.TryPeek(out (long Frame, PixelBufferState Buffer) capture) || capture.Frame != frameIndex)
        {
            throw new RecordingException("The frame handed to the encoder is not its oldest capture.");
        }

        _ = _captures.Dequeue();
        try
        {
            Append(capture.Buffer, frameIndex, fps);
        }
        catch
        {
            capture.Buffer.Dispose();
            throw;
        }

        // The encoder holds its own reference to every buffer it accepted; this one is kept until the next one is handed over.
        _held?.Dispose();
        _held = capture.Buffer;
    }

    /// <inheritdoc />
    public void EndVideo() => ServiceLookup.Get<IVideoWriter>().FinishVideo(Writer);

    /// <inheritdoc />
    public bool FinishWriting() =>
        ServiceLookup.Get<IVideoWriter>().FinishWriting(Writer) ? true : throw WriterError("Cannot finalize recording at " + _destination);

    /// <inheritdoc />
    public void Cancel() => ServiceLookup.Get<IVideoWriter>().CancelWriting(Writer);

    private bool Reserve()
    {
        if (_reserved is not null)
        {
            return true;
        }

        int status = ServiceLookup.Get<IVideoWriter>().TryCreatePixelBuffer(Writer, out PixelBufferState? buffer);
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
        if (!ServiceLookup.Get<IVideoWriter>().Append(Writer, buffer, frameIndex, fps))
        {
            throw WriterError("Cannot append recording frame");
        }
    }

    private RecordingException WriterError(string message) => new($"{message}: {ServiceLookup.Get<IVideoWriter>().ErrorDescription(Writer)}");
}
