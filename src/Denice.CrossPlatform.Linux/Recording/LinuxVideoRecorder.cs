// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Hardware.Recording;
using Denice.CrossPlatform.Linux.Posix;
using Denice.Desktop.Recording;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// Records the compositor's hardware video and the browser's mixed audio into one MP4: CUDA frames through the selected
/// NVENC encoder and h264parse, and the audio track (<see cref="RecordingAudioBranch"/>) through avenc_aac and aacparse,
/// both into mp4mux. Video timestamps and audio sample positions share the recorder's origin on the recording clock. It
/// keeps the recording's decisions (the pipeline shape, frame checks and increasing timestamps, backpressure, the
/// end-of-stream and state waits, error latching and the start-up cleanup) and reaches GStreamer and CUDA only through
/// <see cref="IGstMedia"/> and <see cref="ICudaDriver"/>, so the logic runs against fakes on any machine.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "A GCHandle retains the owner until native processing stops and all resources are explicitly released.")]
internal sealed class LinuxVideoRecorder : IRecorderAudio, IDisposable
{
    /// <summary>The appsrc queue depth at which a frame is refused (backpressure).</summary>
    internal const ulong MaximumQueuedFrames = 3;

    /// <summary>The retained device-frame count at which a frame is refused (backpressure).</summary>
    internal const int MaximumOutstandingFrames = 6;

    /// <summary>The longest wait for a requested pipeline state, in nanoseconds.</summary>
    internal const ulong StateTimeout = 5_000_000_000;

    /// <summary>The longest wait for the muxer's end of stream, in nanoseconds.</summary>
    internal const ulong FinishTimeout = 30_000_000_000;

    /// <summary>GST_STATE_NULL.</summary>
    internal const int NullState = 1;

    /// <summary>GST_STATE_READY.</summary>
    internal const int ReadyState = 2;

    /// <summary>GST_STATE_PLAYING.</summary>
    internal const int PlayingState = 4;

    /// <summary>GST_MESSAGE_EOS.</summary>
    internal const uint EndMessage = 1;

    /// <summary>GST_MESSAGE_ERROR.</summary>
    internal const uint ErrorMessage = 2;
    private readonly Lock _gate = new();
    private readonly int _width;
    private readonly int _height;
    private readonly TimeProvider _clock;
    private readonly RecordingAudioTimeline _audioTimeline;
    private readonly IGstMedia _media;
    private AudioTrack? _audio;
    private LinuxCudaContext? _cuda;
    private GstHardwareEncoder? _encoder;
    private SafeFileHandle? _file;
    private GCHandle _lifetime;
    private nint _pipeline;
    private nint _bus;
    private nint _source;
    private ulong _lastTimestamp;
    private ulong _lastDuration;
    private bool _streamEnded;
    private bool _endReceived;
    private bool _disposed;
    private Exception? _failure;

    private LinuxVideoRecorder(IGstMedia media, int width, int height, TimeProvider clock)
    {
        _media = media;
        _width = width;
        _height = height;
        _clock = clock;
        _audioTimeline = RecordingAudioTimeline.Create(clock, () => OriginTimestamp);
    }

    /// <summary>Gets the monotonic origin shared by video timestamps and audio sample positions.</summary>
    internal long OriginTimestamp { get; private set; }

    /// <summary>Gets the actual selected hardware factory.</summary>
    internal string HardwareEncoder { get; private set; } = string.Empty;

    /// <summary>Gets the number of input buffers accepted by appsrc, not a measured distinct-frame rate.</summary>
    internal ulong SubmittedFrames { get; private set; }

    /// <summary>Gets a value indicating whether muxer EOS and native pipeline shutdown completed.</summary>
    internal bool Finished { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        StopPipeline();
        _cuda?.Dispose();
        _cuda = null;
        _disposed = true;
        if (_lifetime.IsAllocated)
        {
            _lifetime.Free();
        }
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
    public void AppendAudio(ReadOnlySpan<float> planarSamples, int channels, int frames, int sampleRate, long ptsMilliseconds)
    {
        lock (_gate)
        {
            if (_disposed || _streamEnded || Finished || _audio is null)
            {
                return;
            }

            RecordingAudioTimeline.Placement placement = _audioTimeline.Place(ptsMilliseconds, frames, sampleRate, _audio.CommittedPosition);
            try
            {
                CheckErrors();
                _audio.Append(planarSamples, channels, frames, sampleRate, placement);
                _audioTimeline.Advance(placement.Position, frames);
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException)
            {
                // The desktop's forwarder turns an IOException into the recording failure; the recording stops taking audio.
                throw new IOException($"{exception.Message} {RecordingAudioTimeline.DescribePacket(channels, frames, sampleRate, ptsMilliseconds, placement.Position)}. {_audioTimeline.Describe()}", exception);
            }
        }
    }

    /// <summary>Creates a capability-selected hardware video pipeline with its audio track and an exclusive MP4 destination.</summary>
    /// <param name="graphics">The compositor owner, which outlives this recorder.</param>
    /// <param name="baseDirectory">The packaged application directory.</param>
    /// <param name="path">The new destination path.</param>
    /// <param name="width">The fixed recording width.</param>
    /// <param name="height">The fixed recording height.</param>
    /// <param name="clock">The shared recording clock; video timestamps are measured from <see cref="OriginTimestamp"/> on it.</param>
    /// <returns>The native recorder.</returns>
    /// <exception cref="InvalidOperationException">An element of the audio track is unavailable; the message names it.</exception>
    internal static LinuxVideoRecorder Create(LinuxGpuContext graphics, string baseDirectory, string path, int width, int height, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(clock);
        IGstMedia media = GstMedia.Create(baseDirectory);
        return Create(graphics, path, width, height, clock, media, CudaDriver.Create(media), LinuxPosixVariant.CreateRecordingFile);
    }

    /// <summary>Creates the recorder on given media and CUDA adapters and a given exclusive destination creator.</summary>
    /// <param name="graphics">The compositor owner, which outlives this recorder.</param>
    /// <param name="path">The new destination path.</param>
    /// <param name="width">The fixed recording width.</param>
    /// <param name="height">The fixed recording height.</param>
    /// <param name="clock">The shared recording clock.</param>
    /// <param name="media">The initialized packaged media runtime.</param>
    /// <param name="cuda">The CUDA driver.</param>
    /// <param name="createFile">Creates the destination exclusively and returns its descriptor.</param>
    /// <returns>The native recorder.</returns>
    /// <exception cref="InvalidOperationException">An element of the audio track is unavailable; the message names it.</exception>
    internal static LinuxVideoRecorder Create(LinuxGpuContext graphics, string path, int width, int height, TimeProvider clock, IGstMedia media, ICudaDriver cuda, Func<string, SafeFileHandle> createFile)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(cuda);
        ArgumentNullException.ThrowIfNull(createFile);
        var owner = new LinuxVideoRecorder(media, width, height, clock);
        owner._lifetime = GCHandle.Alloc(owner);
        try
        {
            owner.Initialize(graphics, path, cuda, createFile);
            owner.OriginTimestamp = clock.GetTimestamp();
            return owner;
        }
        catch (Exception startup)
        {
            try
            {
                owner.Dispose();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Linux encoder startup and native cleanup failed; resources remain retained.", startup, cleanup);
            }

            throw;
        }
    }

    /// <summary>Submits the original timestamp, returning false before copying when bounded capacity is unavailable.</summary>
    /// <param name="texture">The completed fixed-size compositor image.</param>
    /// <param name="timestamp">Its original presentation time in nanoseconds.</param>
    /// <param name="duration">Its duration in nanoseconds.</param>
    /// <returns>Whether the frame was accepted; the caller retains an unaccepted recording slot.</returns>
    /// <remarks>Call from the creating graphics thread. This method never renumbers timestamps after backpressure.</remarks>
    internal bool TryAppend(LinuxOwnedTexture texture, ulong timestamp, ulong duration)
    {
        ArgumentNullException.ThrowIfNull(texture);
        lock (_gate)
        {
            return TryAppendLocked(texture, timestamp, duration);
        }
    }

    /// <summary>Completes MP4 muxing and stops native processing before reporting success.</summary>
    internal void Finish()
    {
        lock (_gate)
        {
            FinishLocked();
        }
    }

    private static void RequireFlow(int flow, string operation)
    {
        if (flow != 0)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"GStreamer could not {operation}; flow status {flow}."));
        }
    }

    private InvalidOperationException ReadError(nint message) =>
        new(_media.ErrorText(message) ?? "The native hardware encoding pipeline failed.");

    private void LinkAudioBranch(nint[] audio, nint muxer)
    {
        for (int index = 0; index < audio.Length; index++)
        {
            nint next = index + 1 < audio.Length ? audio[index + 1] : muxer;
            if (!_media.Link(audio[index], next))
            {
                GstElementSpec element = RecordingAudioBranch.Elements[index];
                throw new NotSupportedException($"The recording's audio track cannot link {element.Factory} to {(index + 1 < audio.Length ? RecordingAudioBranch.Elements[index + 1].Factory : "mp4mux")}.");
            }
        }
    }

    private bool TryAppendLocked(LinuxOwnedTexture texture, ulong timestamp, ulong duration)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_streamEnded || Finished)
        {
            throw new InvalidOperationException("The Linux recording stream has ended.");
        }

        if (texture.Width != _width || texture.Height != _height || duration == 0
            || timestamp >= ulong.MaxValue - duration || (SubmittedFrames != 0 && timestamp <= _lastTimestamp))
        {
            throw new ArgumentException("The recording frame must match its dimensions and preserve increasing finite timestamps.", nameof(texture));
        }

        CheckErrors();

        // While no browser stream is active the video's time is known silence; the track keeps pace with the video.
        if (!_audioTimeline.IsStreamActive)
        {
            _audio!.AdvanceSilenceTo(RecordingAudioBranch.SamplePosition(timestamp));
        }

        _audio!.Drain();
        if (_media.QueuedBuffers(_source) >= MaximumQueuedFrames || _cuda!.OutstandingFrames >= MaximumOutstandingFrames)
        {
            return false;
        }

        try
        {
            PushTexture(texture, timestamp, duration);
            _lastTimestamp = timestamp;
            _lastDuration = duration;
            SubmittedFrames++;
            CheckErrors();
            return true;
        }
        catch (Exception error)
        {
            _failure ??= error;
            throw;
        }
    }

    private void FinishLocked()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Finished)
        {
            return;
        }

        CheckErrors();
        if (SubmittedFrames == 0)
        {
            throw new InvalidOperationException("Cannot finalize a Linux recording without video frames.");
        }

        if (!_streamEnded)
        {
            // The audio track ends at the end of the last video frame, so both tracks cover the same time.
            _audio!.AdvanceSilenceTo(RecordingAudioBranch.SamplePosition(_lastTimestamp + _lastDuration));
            _audio.Finish();
            RequireFlow(_media.EndStream(_source), "end the input stream");
            _streamEnded = true;
        }

        if (!_endReceived)
        {
            nint message = _media.PopMessage(_bus, FinishTimeout, EndMessage | ErrorMessage);
            if (message == 0)
            {
                throw new TimeoutException("The Linux MP4 muxer did not finish within 30 seconds.");
            }

            ConsumeMessage(message);
        }

        StopPipeline();
        CheckErrors();
        if (_cuda!.OutstandingFrames != 0)
        {
            throw new InvalidOperationException("The Linux encoder has not released all device frames.");
        }

        Finished = true;
    }

    [SuppressMessage("Reliability", "S3869", Justification = "fdsink accepts an integer descriptor; this owner retains its SafeFileHandle until the native pipeline is NULL and released.")]
    private void Initialize(LinuxGpuContext graphics, string path, ICudaDriver cuda, Func<string, SafeFileHandle> createFile)
    {
        _cuda = LinuxCudaContext.Create(graphics, cuda);
        _encoder = GstHardwareEncoder.Create(_media, _cuda, _width, _height);
        HardwareEncoder = _encoder.FactoryName;
        _pipeline = _media.NewPipeline("denice-video-recording");
        if (_pipeline == 0)
        {
            throw new InvalidOperationException("GStreamer could not create the recording pipeline.");
        }

        _bus = _media.Bus(_pipeline);
        if (_bus == 0 || !_media.AddToPipeline(_pipeline, _encoder.Element))
        {
            throw new InvalidOperationException("GStreamer could not retain the hardware encoder in its pipeline.");
        }

        _source = Add("appsrc", "libgstapp.so", "compositor-input");
        nint parser = Add("h264parse", "libgstvideoparsersbad.so", "video-parser");
        nint muxer = Add("mp4mux", "libgstisomp4.so", "recording-muxer");
        nint sink = Add("fdsink", "libgstcoreelements.so", "recording-output");

        // The audio track is part of every recording: an element it cannot have fails the start, before the file exists.
        nint[] audio = AddAudioBranch();
        ConfigureInput();
        _audio = AudioTrack.Create(GstAudioInput.Create(_media, audio[0]), _clock);
        _media.SetUInt(_encoder.Element, "bframes", 0);
        _media.SetUInt(_encoder.Element, "rc-lookahead", 0);
        _media.SetBoolean(sink, "sync", false);
        _media.SetBoolean(sink, "async", false);
        _file = createFile(path);
        _media.SetInt(sink, "fd", checked((int)_file.DangerousGetHandle()));
        if (!_media.Link(_source, _encoder.Element)
            || !_media.Link(_encoder.Element, parser)
            || !_media.Link(parser, muxer)
            || !_media.Link(muxer, sink))
        {
            throw new NotSupportedException("The selected hardware elements cannot negotiate the requested recording pipeline.");
        }

        LinkAudioBranch(audio, muxer);

        SetStateAndWait(ReadyState);
        _encoder.RequireContext(_cuda);
        if (!_media.SetState(_pipeline, PlayingState))
        {
            CheckErrors();
            throw new InvalidOperationException("The Linux recording pipeline could not start.");
        }
    }

    private nint Add(string factory, string plugin, string name)
    {
        nint element = _media.CreateElement(factory, plugin, name);
        if (!_media.AddToPipeline(_pipeline, element))
        {
            _media.Release(element);
            throw new InvalidOperationException("GStreamer could not add " + factory + " to the recording pipeline.");
        }

        return element;
    }

    private nint[] AddAudioBranch()
    {
        IReadOnlyList<GstElementSpec> elements = RecordingAudioBranch.Elements;
        var added = new nint[elements.Count];
        for (int index = 0; index < added.Length; index++)
        {
            GstElementSpec element = elements[index];
            try
            {
                added[index] = Add(element.Factory, element.Plugin, element.Name);
            }
            catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
            {
                throw RecordingAudioBranch.StartFailure(element, exception);
            }
        }

        return added;
    }

    private void ConfigureInput()
    {
        if (!_media.ConfigureLiveSource(_source, GstHardwareEncoder.InputCaps(_width, _height), MaximumQueuedFrames))
        {
            throw new InvalidOperationException("GStreamer could not describe the recording input caps.");
        }
    }

    private void PushTexture(LinuxOwnedTexture texture, ulong timestamp, ulong duration)
    {
        LinuxCudaContext.DeviceFrame frame = _cuda!.CopyTexture(texture);
        try
        {
            RequireFlow(_media.PushCudaFrame(_source, frame, _cuda.Driver, timestamp, duration), "queue a CUDA frame");
        }
        catch
        {
            // A frame GStreamer took is released by its final memory reference; only an untransferred one is ours.
            if (!frame.IsNativeOwned)
            {
                frame.Dispose();
            }

            throw;
        }
    }

    private void CheckErrors()
    {
        _failure ??= _cuda?.ReleaseFailure;
        if (_failure is not null)
        {
            throw new InvalidOperationException("Linux recording failed.", _failure);
        }

        if (_bus == 0)
        {
            return;
        }

        nint message;
        while ((message = _media.PopMessage(_bus, 0, EndMessage | ErrorMessage)) != 0)
        {
            ConsumeMessage(message);
        }
    }

    private void ConsumeMessage(nint message)
    {
        try
        {
            uint type = _media.MessageType(message);
            if (type == EndMessage && _streamEnded)
            {
                _endReceived = true;
                return;
            }

            _failure = type == ErrorMessage
                ? ReadError(message) : new InvalidOperationException("The native recording pipeline ended before the requested finalization.");
            throw _failure;
        }
        finally
        {
            _media.ReleaseMessage(message);
        }
    }

    private void SetStateAndWait(int state)
    {
        if (!_media.SetState(_pipeline, state))
        {
            throw new InvalidOperationException("The Linux media pipeline rejected its requested state.");
        }

        // SetState itself can block synchronously; this timeout only bounds the subsequent query.
        int result = _media.GetState(_pipeline, out int current, StateTimeout);
        if (result is 0 or 2 || current != state)
        {
            throw new InvalidOperationException("The Linux media pipeline did not complete its requested state transition.");
        }
    }

    private void StopPipeline()
    {
        if (_pipeline != 0)
        {
            // Failure leaves the pipeline, file handle and self-root retained.
            // A native worker must never write through a recycled descriptor.
            SetStateAndWait(NullState);
            if (_bus != 0)
            {
                _media.Release(_bus);
                _bus = 0;
            }

            _media.Release(_pipeline);
            _pipeline = 0;
            _source = 0;
        }

        _encoder?.Dispose();
        _encoder = null;
        _file?.Dispose();
        _file = null;
    }
}
