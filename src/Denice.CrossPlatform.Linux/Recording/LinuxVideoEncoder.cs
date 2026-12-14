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
/// The Linux hardware H.264/AAC MP4 encoder for the shared <see cref="RecordingPipeline"/>: NVENC through GStreamer
/// (<see cref="GstRecordingGraph"/>) fed from CUDA (<see cref="LinuxCudaContext"/>). Its own parts are only what differs
/// on Linux: a frame is captured by queueing a copy of the recording texture into device-only CUDA memory on the CUDA
/// context's stream, without waiting; the capture has finished once that copy's CUDA event has; the finished frame stays
/// the held frame and is pushed again for held slots; readiness is the appsrc queue below three frames and fewer than six retained
/// device frames; frame times are nanoseconds; the AAC input is interleaved float32; the hardware factory is chosen by
/// capability; and the output file is created exclusively and handed to GStreamer by descriptor. GStreamer and CUDA
/// failures become <see cref="RecordingException"/>.
/// </summary>
internal sealed class LinuxVideoEncoder : IVideoEncoder
{
    /// <summary>The retained device-frame count at which a frame is refused (backpressure).</summary>
    internal const int MaximumOutstandingFrames = LinuxCudaContext.FrameCapacity;

    private const ulong NanosecondsPerSecond = 1_000_000_000;
    private readonly Queue<CapturedFrame> _captures = new();
    private SKSizeI _size;
    private LinuxCudaContext? _cuda;
    private GstRecordingGraph? _graph;
    private LinuxCudaContext.DeviceFrame? _held;

    /// <summary>Initializes a new instance of the <see cref="LinuxVideoEncoder"/> class, with nothing native yet; made only
    /// in <see cref="Registration.Register"/>. <see cref="Start"/> opens it for one recording.</summary>
    internal LinuxVideoEncoder()
    {
    }

    /// <summary>Gets the actual selected hardware factory.</summary>
    public string Name => Graph.HardwareEncoder;

    /// <inheritdoc />
    public IAudioTrackInput Audio => ServiceLookup.Get<AudioInputMaker>()(Graph.AudioSource);

    /// <inheritdoc />
    public bool IsReadyForVideo => Graph.QueuedFrames < GstRecordingGraph.MaximumQueuedFrames && Cuda.OutstandingFrames < MaximumOutstandingFrames;

    /// <inheritdoc />
    public string Readiness => string.Create(CultureInfo.InvariantCulture, $"source queue {Graph.QueuedFrames}/{GstRecordingGraph.MaximumQueuedFrames}, CUDA frames held {Cuda.OutstandingFrames}/{MaximumOutstandingFrames} (slot x GStreamer references: {Cuda.HeldFrames})");

    /// <summary>Gets the number of video buffers currently queued in appsrc.</summary>
    internal ulong QueuedVideoBuffers => Graph.QueuedFrames;

    /// <summary>Gets the CUDA input frames currently held by the recording graph.</summary>
    internal int HeldVideoFrames => Cuda.OutstandingFrames;

    private GstRecordingGraph Graph => _graph!;

    private LinuxCudaContext Cuda => _cuda!;

    /// <inheritdoc />
    public void ThrowIfFailed() => Guard(Graph.CheckErrors);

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
            LinuxCudaContext.DeviceFrame frame;
            try
            {
                frame = Cuda.CopyTexture(texture);
            }
            finally
            {
                // The CUDA interop works on the GLES texture outside Skia, so Skia must not trust its cached GL state.
                ServiceLookup.Get<IEglGraphics>().ResetSkia();
            }

            frame.Slot = frameIndex;
            _captures.Enqueue(new CapturedFrame(frameIndex, frame));
        });
    }

    /// <inheritdoc />
    public bool IsCaptured(long frameIndex)
    {
        bool copied = false;
        Guard(() => copied = Cuda.IsCopied(Captured(frameIndex).Frame));
        return copied;
    }

    /// <inheritdoc />
    public void Submit(long frameIndex, int fps)
    {
        LinuxCudaContext.DeviceFrame frame = Captured(frameIndex).Frame;
        _ = _captures.Dequeue();
        Guard(() =>
        {
            try
            {
                Graph.Push(frame, FrameTime(frameIndex, fps), FrameDuration(frameIndex, fps));
            }
            catch
            {
                // A frame GStreamer took is released by its final memory reference; only this reference is dropped.
                frame.Dispose();
                throw;
            }

            _held?.Dispose();
            _held = frame;
        });
    }

    /// <inheritdoc />
    public void EndVideo() => Guard(Graph.EndVideo);

    /// <inheritdoc />
    public bool FinishWriting()
    {
        Guard(() =>
        {
            Graph.WaitForEnd();
            ReleaseHeld();
            if (Cuda.OutstandingFrames != 0)
            {
                throw new InvalidOperationException("The Linux encoder has not released all device frames.");
            }
        });
        return true;
    }

    /// <summary>Stops native processing of a recording that has no video, without its end of stream.</summary>
    public void Cancel() => Guard(Graph.StopPipeline);

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <summary>
    /// Records the desktop window's frames at a size: loads the packaged media runtime, then builds the recording's CUDA
    /// context on the window's GPU context and its graph, which creates the destination and plays. A failed start releases
    /// what it built.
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

        if (_graph is not null || _cuda is not null)
        {
            throw new InvalidOperationException("The Linux encoder is already recording.");
        }

        LinuxDesktopWindow window = ServiceLookup.Get<LinuxDesktopWindow>();
        window.StartRecording(size);
        _size = size;
        ServiceLookup.Get<IGstMedia>().Initialize(ServiceLookup.Get<IEnvironment>().GetBaseDirectory());
        try
        {
            _cuda = LinuxCudaContext.Create(window.Graphics);
            RecordingFileMaker createFile = ServiceLookup.Get<RecordingFileMaker>();
            _graph = GstRecordingGraph.Create(_cuda, path, size.Width, size.Height, framesPerSecond, file => createFile(file));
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
        _graph?.Dispose();
        _graph = null;
        while (_captures.TryDequeue(out CapturedFrame pending))
        {
            pending.Frame.Dispose();
        }

        ReleaseHeld();
        _cuda?.Dispose();
        _cuda = null;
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
        _held?.Dispose();
        _held = null;
    }

    /// <summary>A captured frame whose copy may still run on the CUDA stream.</summary>
    /// <param name="FrameIndex">The frame's slot.</param>
    /// <param name="Frame">The device frame being written.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct CapturedFrame(long FrameIndex, LinuxCudaContext.DeviceFrame Frame);
}
