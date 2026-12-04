// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Hardware.Recording;
using Denice.CrossPlatform.Linux.Posix;
using Denice.Desktop.Recording;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// The Linux hardware H.264/AAC MP4 encoder for the shared <see cref="RecordingPipeline"/>: NVENC through GStreamer
/// (<see cref="GstRecordingGraph"/>) fed from CUDA (<see cref="LinuxCudaContext"/>). Its own parts are only what differs
/// on Linux: a frame is captured by copying the presented GLES texture into device-only CUDA memory, which stays the held
/// frame and is pushed again for held slots; readiness is the appsrc queue below three frames and fewer than six retained
/// device frames; frame times are nanoseconds; the AAC input is interleaved float32; the hardware factory is chosen by
/// capability; and the output file is created exclusively and handed to GStreamer by descriptor. GStreamer and CUDA
/// failures become <see cref="RecordingException"/>.
/// </summary>
internal sealed class LinuxVideoEncoder : IVideoEncoder
{
    /// <summary>The retained device-frame count at which a frame is refused (backpressure).</summary>
    internal const int MaximumOutstandingFrames = 6;

    private const ulong NanosecondsPerSecond = 1_000_000_000;
    private readonly LinuxGpuContext _graphics;
    private readonly Func<LinuxOwnedTexture> _capture;
    private readonly int _width;
    private readonly int _height;
    private LinuxCudaContext? _cuda;
    private GstRecordingGraph? _graph;
    private LinuxCudaContext.DeviceFrame? _held;
    private bool _disposed;

    private LinuxVideoEncoder(LinuxGpuContext graphics, Func<LinuxOwnedTexture> capture, int width, int height)
    {
        _graphics = graphics;
        _capture = capture;
        _width = width;
        _height = height;
    }

    /// <summary>Gets the actual selected hardware factory.</summary>
    public string Name => Graph.HardwareEncoder;

    /// <inheritdoc />
    public IAudioTrackInput Audio => Graph.Audio!;

    /// <inheritdoc />
    public bool IsReadyForVideo => Graph.QueuedFrames < GstRecordingGraph.MaximumQueuedFrames && Cuda.OutstandingFrames < MaximumOutstandingFrames;

    /// <inheritdoc />
    public string Readiness => string.Create(CultureInfo.InvariantCulture, $"source queue {Graph.QueuedFrames}/{GstRecordingGraph.MaximumQueuedFrames}, CUDA frames held {Cuda.OutstandingFrames}/{MaximumOutstandingFrames} (first-last slot x GStreamer references: {Cuda.HeldFrames})");

    private GstRecordingGraph Graph => _graph!;

    private LinuxCudaContext Cuda => _cuda!;

    /// <inheritdoc />
    public void ThrowIfFailed() => Guard(Graph.CheckErrors);

    /// <inheritdoc />
    public void CaptureAndSubmit(long frameIndex, int fps)
    {
        LinuxOwnedTexture texture = _capture();
        if (texture.Width != _width || texture.Height != _height)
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
                _graphics.Egl.ResetSkia();
            }

            frame.FirstSlot = frameIndex;
            frame.LastSlot = frameIndex;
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
    public void SubmitHeld(long frameIndex, int fps)
    {
        LinuxCudaContext.DeviceFrame held = _held ?? throw new RecordingException("No captured frame is held.");
        held.LastSlot = frameIndex;
        Guard(() => Graph.Push(held, FrameTime(frameIndex, fps), FrameDuration(frameIndex, fps)));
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

    /// <summary>Stops and releases the graph, then the held frame and the CUDA context; a failure leaves them retained.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _graph?.Dispose();
        ReleaseHeld();
        _cuda?.Dispose();
        _cuda = null;
        _disposed = true;
    }

    /// <summary>Creates a capability-selected hardware encoder with its audio track and an exclusive MP4 destination.</summary>
    /// <param name="graphics">The compositor owner, which outlives this encoder.</param>
    /// <param name="baseDirectory">The packaged application directory.</param>
    /// <param name="path">The new destination path.</param>
    /// <param name="width">The fixed recording width.</param>
    /// <param name="height">The fixed recording height.</param>
    /// <param name="capture">Returns the presented texture, at the recording size, that a frame captures.</param>
    /// <returns>The started encoder.</returns>
    /// <exception cref="InvalidOperationException">An element of the audio track is unavailable; the message names it.</exception>
    internal static LinuxVideoEncoder Create(LinuxGpuContext graphics, string baseDirectory, string path, int width, int height, Func<LinuxOwnedTexture> capture)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        IGstMedia media = GstMedia.Create(baseDirectory);
        return Create(graphics, path, width, height, capture, media, CudaDriver.Create(media), LinuxPosixVariant.CreateRecordingFile);
    }

    /// <summary>Creates the encoder on given media and CUDA adapters and a given exclusive destination creator.</summary>
    /// <param name="graphics">The compositor owner, which outlives this encoder.</param>
    /// <param name="path">The new destination path.</param>
    /// <param name="width">The fixed recording width.</param>
    /// <param name="height">The fixed recording height.</param>
    /// <param name="capture">Returns the presented texture, at the recording size, that a frame captures.</param>
    /// <param name="media">The initialized packaged media runtime.</param>
    /// <param name="cuda">The CUDA driver.</param>
    /// <param name="createFile">Creates the destination exclusively and returns its descriptor.</param>
    /// <returns>The started encoder.</returns>
    /// <exception cref="InvalidOperationException">An element of the audio track is unavailable; the message names it.</exception>
    internal static LinuxVideoEncoder Create(LinuxGpuContext graphics, string path, int width, int height, Func<LinuxOwnedTexture> capture, IGstMedia media, ICudaDriver cuda, Func<string, SafeFileHandle> createFile)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(cuda);
        ArgumentNullException.ThrowIfNull(createFile);
        var encoder = new LinuxVideoEncoder(graphics, capture, width, height);
        try
        {
            encoder._cuda = LinuxCudaContext.Create(graphics, cuda);
            encoder._graph = GstRecordingGraph.Create(media, encoder._cuda, path, width, height, createFile);
            return encoder;
        }
        catch (Exception startup) when (startup is not AggregateException)
        {
            // A graph whose own cleanup failed reports both and keeps the CUDA context it may still use.
            try
            {
                encoder.Dispose();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Linux encoder startup and native cleanup failed; resources remain retained.", startup, cleanup);
            }

            throw;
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

    private void ReleaseHeld()
    {
        _held?.Dispose();
        _held = null;
    }
}
