// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// The Linux hardware H.264/AAC MP4 encoder for the shared <see cref="RecordingPipeline"/>: NVENC through the native
/// library's GStreamer graph (<see cref="IGstRecorder"/>) fed from its CUDA capture (<see cref="ICudaCapture"/>). Its own parts are only what differs
/// on Linux: a frame is captured by queueing a copy of the recording texture into device-only CUDA memory on the CUDA
/// context's stream, without waiting; the capture has finished once that copy's CUDA event has; the finished frame stays
/// the held frame and is pushed again for held slots; readiness is the appsrc queue below three frames and fewer than six retained
/// device frames; frame times are nanoseconds; the AAC input is interleaved float32; the hardware factory is chosen by
/// capability; and the output file is created exclusively and handed to GStreamer by descriptor. GStreamer and CUDA
/// failures become <see cref="RecordingException"/>.
/// </summary>
internal sealed class LinuxVideoEncoder : IVideoEncoder
{
    /// <summary>The retained device-frame count at which a frame is refused (backpressure), and so the capture's frame pool.</summary>
    internal const int MaximumOutstandingFrames = 6;

    /// <summary>The video input's queue depth at which a frame is refused (backpressure).</summary>
    internal const ulong MaximumQueuedFrames = 3;

    private const ulong NanosecondsPerSecond = 1_000_000_000;
    private readonly Queue<CapturedFrame> _captures = new();
    private SKSizeI _size;
    private Handle? _capture;
    private Handle? _recording;
    private Handle? _held;

    /// <summary>Initializes a new instance of the <see cref="LinuxVideoEncoder"/> class, with nothing native yet; made only
    /// in <see cref="Registration.Register"/>. <see cref="Start"/> opens it for one recording.</summary>
    internal LinuxVideoEncoder()
    {
    }

    /// <summary>Gets the actual selected hardware factory.</summary>
    public string Name => ServiceLookup.Get<IGstRecorder>().EncoderName(Recording);

    /// <inheritdoc />
    public IAudioTrackInput Audio => ServiceLookup.Get<AudioInputMaker>()(Recording);

    /// <inheritdoc />
    public bool IsReadyForVideo => QueuedVideoBuffers < MaximumQueuedFrames && HeldVideoFrames < MaximumOutstandingFrames;

    /// <inheritdoc />
    public string Readiness => string.Create(CultureInfo.InvariantCulture, $"source queue {QueuedVideoBuffers}/{MaximumQueuedFrames}, CUDA frames held {HeldVideoFrames}/{MaximumOutstandingFrames} (slot x GStreamer references: {ServiceLookup.Get<ICudaCapture>().DescribeHeldFrames(CaptureContext)})");

    /// <summary>Gets the number of video buffers currently queued in appsrc.</summary>
    internal ulong QueuedVideoBuffers => ServiceLookup.Get<IGstRecorder>().QueuedVideoFrames(Recording);

    /// <summary>Gets the CUDA input frames currently held by the recording graph.</summary>
    internal int HeldVideoFrames => ServiceLookup.Get<ICudaCapture>().OutstandingFrames(CaptureContext);

    private Handle Recording => _recording!;

    private Handle CaptureContext => _capture!;

    /// <inheritdoc />
    public void ThrowIfFailed() => Guard(() => ServiceLookup.Get<IGstRecorder>().ThrowIfFailed(Recording));

    /// <inheritdoc />
    public void Capture(long frameIndex)
    {
        LinuxOwnedTexture texture = ServiceLookup.Get<LinuxDesktopWindow>().RecordedTexture();
        if (texture.Width != _size.Width || texture.Height != _size.Height)
        {
            throw new RecordingException("The recording frame must match the encoder's dimensions.");
        }

        Guard(() =>
        {
            Handle frame;
            try
            {
                frame = ServiceLookup.Get<ICudaCapture>().CopyTexture(CaptureContext, texture.Texture, texture.Width, texture.Height, frameIndex);
            }
            finally
            {
                // The CUDA interop works on the GLES texture outside Skia, so Skia must not trust its cached GL state.
                ServiceLookup.Get<IEglGraphics>().ResetSkia();
            }

            _captures.Enqueue(new CapturedFrame(frameIndex, frame));
        });
    }

    /// <inheritdoc />
    public bool IsCaptured(long frameIndex)
    {
        bool copied = false;
        Guard(() => copied = ServiceLookup.Get<ICudaCapture>().IsCopied(Captured(frameIndex).Frame));
        return copied;
    }

    /// <inheritdoc />
    public void Submit(long frameIndex, int fps)
    {
        Handle frame = Captured(frameIndex).Frame;
        _ = _captures.Dequeue();
        Guard(() =>
        {
            ICudaCapture cuda = ServiceLookup.Get<ICudaCapture>();
            try
            {
                ServiceLookup.Get<IGstRecorder>().WriteVideo(Recording, frame, FrameTime(frameIndex, fps), FrameDuration(frameIndex, fps));
            }
            catch
            {
                // A frame GStreamer took is released by its final memory reference; only this reference is dropped.
                cuda.ReleaseFrame(frame);
                throw;
            }

            ReleaseHeld();
            _held = frame;
        });
    }

    /// <inheritdoc />
    public void EndVideo() => Guard(() => ServiceLookup.Get<IGstRecorder>().EndVideo(Recording));

    /// <inheritdoc />
    public bool FinishWriting()
    {
        Guard(() =>
        {
            ServiceLookup.Get<IGstRecorder>().WaitForEnd(Recording);
            ReleaseHeld();
            if (HeldVideoFrames != 0)
            {
                throw new InvalidOperationException("The Linux encoder has not released all device frames.");
            }
        });
        return true;
    }

    /// <summary>Stops native processing of a recording that has no video, without its end of stream.</summary>
    public void Cancel() => Guard(() => ServiceLookup.Get<IGstRecorder>().StopPipeline(Recording));

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <summary>
    /// Records the desktop window's frames at a size: makes the window's GPU context current, then opens the recording's CUDA
    /// capture on it (which loads the packaged media runtime) and builds its graph, which creates the destination and
    /// plays. A failed start releases what it built.
    /// </summary>
    /// <param name="path">The new destination path.</param>
    /// <param name="size">The fixed recording size.</param>
    /// <param name="framesPerSecond">The frame rate the desktop records at, which the encoder's input caps declare.</param>
    /// <exception cref="AggregateException">The start failed and so did its native cleanup; resources remain retained.</exception>
    public void Start(string path, SKSizeI size, int framesPerSecond)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (size.Width <= 0 || size.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "The recording size must be positive.");
        }

        if (_recording is not null || _capture is not null)
        {
            throw new InvalidOperationException("The Linux encoder is already recording.");
        }

        LinuxDesktopWindow window = ServiceLookup.Get<LinuxDesktopWindow>();
        window.StartRecording(size);
        _size = size;
        try
        {
            window.Graphics.MakeCurrent();
            _capture = ServiceLookup.Get<ICudaCapture>().Open(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), MaximumOutstandingFrames);
            RecordingFileMaker createFile = ServiceLookup.Get<RecordingFileMaker>();
            var format = new GstRecordingFormat(size.Width, size.Height, framesPerSecond, MaximumQueuedFrames, IAudioTrackInput.SampleRate, IAudioTrackInput.Channels);
            _recording = ServiceLookup.Get<IGstRecorder>().Create(_capture, path, format, file => createFile(file));
        }
        catch (Exception startup) when (startup is not AggregateException)
        {
            // A graph whose own cleanup failed reports both and keeps the CUDA context it may still use.
            try
            {
                Close();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Linux encoder startup and native cleanup failed; resources remain retained.", startup, cleanup);
            }

            throw;
        }
    }

    /// <summary>
    /// Stops and releases the graph, then the last captured frame and the CUDA context; a failure leaves them retained. The next
    /// <see cref="Start"/> opens the encoder again.
    /// </summary>
    public void Close()
    {
        if (_recording is { } recording)
        {
            ServiceLookup.Get<IGstRecorder>().Release(recording);
            _recording = null;
        }

        while (_captures.TryDequeue(out CapturedFrame pending))
        {
            ServiceLookup.Get<ICudaCapture>().ReleaseFrame(pending.Frame);
        }

        ReleaseHeld();
        if (_capture is { } capture)
        {
            ServiceLookup.Get<ICudaCapture>().Close(capture);
            _capture = null;
        }
    }

    /// <summary>Gets a frame's presentation time in nanoseconds.</summary>
    /// <param name="frameIndex">The frame's timestamp numerator.</param>
    /// <param name="fps">The frame's timestamp denominator.</param>
    /// <returns>The time.</returns>
    internal static ulong FrameTime(long frameIndex, int fps) => checked((ulong)frameIndex * NanosecondsPerSecond / (ulong)fps);

    /// <summary>Gets a frame's duration, as the difference of its end and start times so consecutive frames never drift.</summary>
    /// <param name="frameIndex">The frame's timestamp numerator.</param>
    /// <param name="fps">The frame's timestamp denominator.</param>
    /// <returns>The duration in nanoseconds.</returns>
    internal static ulong FrameDuration(long frameIndex, int fps) => FrameTime(frameIndex + 1, fps) - FrameTime(frameIndex, fps);

    private static void Guard(Action step)
    {
        try
        {
            step();
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or IOException && exception is not RecordingException)
        {
            throw new RecordingException(exception.Message, exception);
        }
    }

    /// <summary>Gets the oldest capture, which must be the frame asked about: captures finish and submit in order.</summary>
    private CapturedFrame Captured(long frameIndex) =>
        _captures.TryPeek(out CapturedFrame oldest) && oldest.FrameIndex == frameIndex
            ? oldest
            : throw new RecordingException(string.Create(CultureInfo.InvariantCulture, $"Frame {frameIndex} is not the encoder's oldest capture."));

    private void ReleaseHeld()
    {
        if (_held is { } held)
        {
            ServiceLookup.Get<ICudaCapture>().ReleaseFrame(held);
            _held = null;
        }
    }

    /// <summary>A captured frame whose copy may still run on the CUDA stream.</summary>
    /// <param name="FrameIndex">The frame's slot.</param>
    /// <param name="Frame">The device frame being written.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct CapturedFrame(long FrameIndex, Handle Frame);
}
