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
/// copying the presented GPU frame into a pixel buffer from the writer's pool; readiness is the video input's readiness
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

    /// <summary>Gets or sets the movie fragment interval the next start uses (PROBE ONLY; 0 for none).</summary>
    internal int? ProbeFragmentSeconds { get; set; }

    /// <summary>Gets the writer's status and error (PROBE ONLY).</summary>
    internal string ProbeWriterState => _writer is null ? "no writer" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"writing={ServiceLookup.Get<IVideoWriter>().IsWriting(_writer)} ready={ServiceLookup.Get<IVideoWriter>().IsReadyForVideo(_writer)} error={ServiceLookup.Get<IVideoWriter>().ErrorDescription(_writer)}");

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
            if (!writer.Start(_writer, FrameClock.DefaultFramesPerSecond, ProbeFragmentSeconds ?? ProbeProcessFragmentSeconds()))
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
            MacGpuWindow window = ServiceLookup.Get<IDesktopWindow>() as MacGpuWindow ?? throw new RecordingException("The encoder captures the macOS window.");
            window.CopyRecordingFrame(buffer, _size);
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
    public void EndVideo() => ServiceLookup.Get<IVideoWriter>().FinishVideo(Writer);

    /// <inheritdoc />
    public bool FinishWriting() =>
        ServiceLookup.Get<IVideoWriter>().FinishWriting(Writer) ? true : throw WriterError("Cannot finalize recording; recoverable fragments remain at " + _destination);

    /// <inheritdoc />
    public void Cancel() => ServiceLookup.Get<IVideoWriter>().CancelWriting(Writer);

    // PROBE ONLY: DENICE_PROBE_FRAGMENT_SECONDS sets the process's fragment interval (fixture children inherit it).
    private static int ProbeProcessFragmentSeconds() =>
        ServiceLookup.Get<Denice.Abstractions.Contracts.IEnvironment>().GetEnvironmentVariable("DENICE_PROBE_FRAGMENT_SECONDS") is { Length: > 0 } value
            ? int.Parse(value, System.Globalization.CultureInfo.InvariantCulture)
            : RecordingPipeline.MovieFragmentSeconds;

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
