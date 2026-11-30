// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Posix;
using Denice.CrossPlatform.Recording;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// Records the compositor's hardware video and the browser's mixed audio into one MP4: CUDA frames through the selected
/// NVENC encoder and h264parse, and the audio track (<see cref="RecordingAudioBranch"/>) through avenc_aac and aacparse,
/// both into mp4mux. Video timestamps and audio sample positions share the recorder's origin on the recording clock.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "A GCHandle retains the owner until native processing stops and all resources are explicitly released.")]
internal sealed class LinuxVideoRecorder : IRecorderAudio, IDisposable
{
    private const int NullState = 1;
    private const int ReadyState = 2;
    private const int PlayingState = 4;
    private const ulong StateTimeout = 5_000_000_000;
    private const uint EndMessage = 1;
    private const uint ErrorMessage = 2;
    private readonly Lock _gate = new();
    private readonly int _width;
    private readonly int _height;
    private readonly TimeProvider _clock;
    private readonly RecordingAudioTimeline _audioTimeline;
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

    private LinuxVideoRecorder(int width, int height, TimeProvider clock)
    {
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
    public void AppendAudio(nint planarFloatPointers, int channels, int frames, int sampleRate, long ptsMilliseconds)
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
                _audio.Append(planarFloatPointers, channels, frames, sampleRate, placement);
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
        GstRuntime.Initialize(baseDirectory);
        var owner = new LinuxVideoRecorder(width, height, clock);
        owner._lifetime = GCHandle.Alloc(owner);
        try
        {
            owner.Initialize(graphics, path);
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

    private static InvalidOperationException ReadError(nint message)
    {
        GstPipelineNative.ParseError(message, out nint error, out nint debug);
        try
        {
            return GstRuntime.ReadError(error, "The native hardware encoding pipeline failed.");
        }
        finally
        {
            GstNative.Free(debug);
        }
    }

    private static void LinkAudioBranch(nint[] audio, nint muxer)
    {
        for (int index = 0; index < audio.Length; index++)
        {
            nint next = index + 1 < audio.Length ? audio[index + 1] : muxer;
            if (GstPipelineNative.Link(audio[index], next) == 0)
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
        if (GstPipelineNative.QueuedBuffers(_source) >= 3 || _cuda!.OutstandingFrames >= 6)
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
            RequireFlow(GstPipelineNative.EndStream(_source), "end the input stream");
            _streamEnded = true;
        }

        if (!_endReceived)
        {
            nint message = GstPipelineNative.PopBus(_bus, 30_000_000_000, EndMessage | ErrorMessage);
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
    private void Initialize(LinuxGpuContext graphics, string path)
    {
        _cuda = LinuxCudaContext.Create(graphics);
        _encoder = GstHardwareEncoder.Create(_cuda, _width, _height);
        HardwareEncoder = _encoder.FactoryName;
        _pipeline = GstPipelineNative.NewPipeline("denice-video-recording");
        if (_pipeline == 0)
        {
            throw new InvalidOperationException("GStreamer could not create the recording pipeline.");
        }

        _bus = GstPipelineNative.GetBus(_pipeline);
        if (_bus == 0 || GstPipelineNative.AddElement(_pipeline, _encoder.Element) == 0)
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
        _audio = AudioTrack.Create(GstAudioInput.Create(audio[0]), _clock);
        GstProperties.SetUInt(_encoder.Element, "bframes", 0);
        GstProperties.SetUInt(_encoder.Element, "rc-lookahead", 0);
        GstProperties.SetBoolean(sink, "sync", false);
        GstProperties.SetBoolean(sink, "async", false);
        _file = LinuxPosixVariant.CreateRecordingFile(path);
        GstProperties.SetInt(sink, "fd", checked((int)_file.DangerousGetHandle()));
        if (GstPipelineNative.Link(_source, _encoder.Element) == 0
            || GstPipelineNative.Link(_encoder.Element, parser) == 0
            || GstPipelineNative.Link(parser, muxer) == 0
            || GstPipelineNative.Link(muxer, sink) == 0)
        {
            throw new NotSupportedException("The selected hardware elements cannot negotiate the requested recording pipeline.");
        }

        LinkAudioBranch(audio, muxer);

        SetStateAndWait(ReadyState);
        _encoder.RequireContext(_cuda);
        if (GstPipelineNative.SetState(_pipeline, PlayingState) == 0)
        {
            CheckErrors();
            throw new InvalidOperationException("The Linux recording pipeline could not start.");
        }
    }

    private nint Add(string factory, string plugin, string name)
    {
        nint element = GstRuntime.CreateElement(factory, plugin, name);
        if (GstPipelineNative.AddElement(_pipeline, element) == 0)
        {
            GstNative.Unref(element);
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
        nint caps = GstHardwareEncoder.CreateInputCaps(_width, _height);
        try
        {
            GstPipelineNative.ConfigureLiveSource(_source, caps, 3);
        }
        finally
        {
            GstNative.UnrefMiniObject(caps);
        }
    }

    private void PushTexture(LinuxOwnedTexture texture, ulong timestamp, ulong duration)
    {
        nint buffer = GstPipelineNative.NewBuffer();
        if (buffer == 0)
        {
            throw new InvalidOperationException("GStreamer could not allocate a recording buffer.");
        }

        nint memory = 0;
        LinuxCudaContext.DeviceFrame? frame = null;
        bool transferred = false;
        try
        {
            frame = _cuda!.CopyTexture(texture);
            memory = GstCudaMemory.Create(frame);
            transferred = true;
            GstPipelineNative.AppendMemory(buffer, memory);
            memory = 0;
            GstPipelineNative.SetTiming(buffer, timestamp, duration);
            nint submitted = buffer;
            buffer = 0;
            RequireFlow(GstPipelineNative.PushBuffer(_source, submitted), "queue a CUDA frame");
        }
        finally
        {
            if (buffer != 0)
            {
                GstNative.UnrefMiniObject(buffer);
            }

            if (memory != 0)
            {
                GstNative.UnrefMiniObject(memory);
            }

            if (!transferred)
            {
                frame?.Dispose();
            }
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
        while ((message = GstPipelineNative.PopBus(_bus, 0, EndMessage | ErrorMessage)) != 0)
        {
            ConsumeMessage(message);
        }
    }

    private void ConsumeMessage(nint message)
    {
        try
        {
            if (GstPipelineNative.MessageType(message) == EndMessage && _streamEnded)
            {
                _endReceived = true;
                return;
            }

            _failure = GstPipelineNative.MessageType(message) == ErrorMessage
                ? ReadError(message) : new InvalidOperationException("The native recording pipeline ended before the requested finalization.");
            throw _failure;
        }
        finally
        {
            GstNative.UnrefMiniObject(message);
        }
    }

    private void SetStateAndWait(int state)
    {
        if (GstPipelineNative.SetState(_pipeline, state) == 0)
        {
            throw new InvalidOperationException("The Linux media pipeline rejected its requested state.");
        }

        // SetState itself can block synchronously; this timeout only bounds the subsequent query.
        int result = GstPipelineNative.GetState(_pipeline, out int current, out _, StateTimeout);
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
                GstNative.Unref(_bus);
                _bus = 0;
            }

            GstNative.Unref(_pipeline);
            _pipeline = 0;
            _source = 0;
        }

        _encoder?.Dispose();
        _encoder = null;
        _file?.Dispose();
        _file = null;
    }
}
