// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Composition;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// Writes the compositor's hardware video and the browser's mixed audio into one MP4: CUDA frames through the selected
/// NVENC encoder and h264parse, and the audio track (<see cref="GstAudioBranch"/>) through avenc_aac and aacparse,
/// both into mp4mux and an fdsink on the exclusively created output file. It is the Linux recording's GStreamer graph
/// (<see cref="IGstRecorder"/>) and keeps the graph's decisions (the pipeline shape, the end-of-stream and state waits,
/// error latching and the start-up cleanup) and reaches GStreamer and CUDA only through <see cref="IGstMedia"/> and
/// <see cref="LinuxCudaContext"/>, so the logic runs against fakes on any machine.
/// </summary>
internal sealed class GstRecordingGraph : IGstRecording
{
    /// <summary>The longest wait for a requested pipeline state, in nanoseconds.</summary>
    internal const ulong StateTimeout = 5_000_000_000;

    /// <summary>GST_CLOCK_TIME_NONE: the muxer's end of stream is awaited without a native bound; the recording pipeline's timeout bounds it.</summary>
    internal const ulong Unbounded = ulong.MaxValue;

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
    private readonly GstRecordingFormat _format;
    private LinuxCudaContext? _cuda;
    private GstHardwareEncoder? _encoder;
    private SafeFileHandle? _file;
    private GCHandle _lifetime;
    private nint _pipeline;
    private nint _bus;
    private nint _source;
    private bool _streamEnded;
    private bool _endReceived;
    private bool _disposed;
    private Exception? _failure;

    private GstRecordingGraph(GstRecordingFormat format)
    {
        _format = format;
    }

    /// <inheritdoc />
    public string EncoderName => HardwareEncoder;

    /// <inheritdoc />
    public ulong QueuedVideoFrames => ServiceLookup.Get<IGstMedia>().QueuedBuffers(_source);

    /// <inheritdoc />
    public ulong QueuedAudioBuffers => ServiceLookup.Get<IGstMedia>().QueuedBuffers(AudioSource);

    /// <summary>Gets the actual selected hardware factory.</summary>
    internal string HardwareEncoder { get; private set; } = string.Empty;

    /// <summary>Gets the audio track's appsrc, zero before the graph is built.</summary>
    internal nint AudioSource { get; private set; }

    /// <summary>Stops native processing if it still runs, then lets the graph go; later calls do nothing.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        StopPipeline();
        _disposed = true;
        if (_lifetime.IsAllocated)
        {
            _lifetime.Free();
        }
    }

    /// <summary>Builds the video and audio graph on the recording's CUDA context, creates the destination and plays.</summary>
    /// <param name="cuda">The recording's CUDA context, which outlives the graph.</param>
    /// <param name="path">The new destination path.</param>
    /// <param name="format">The fixed video and the audio the recording takes.</param>
    /// <param name="createFile">Creates the destination exclusively and returns its descriptor.</param>
    /// <returns>The playing graph, rooted until it is disposed.</returns>
    /// <exception cref="InvalidOperationException">An element of the audio track is unavailable; the message names it.</exception>
    /// <exception cref="AggregateException">The start failed and so did its native cleanup; resources remain retained.</exception>
    internal static GstRecordingGraph Create(LinuxCudaContext cuda, string path, GstRecordingFormat format, Func<string, SafeFileHandle> createFile)
    {
        ArgumentNullException.ThrowIfNull(cuda);
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(createFile);
        var graph = new GstRecordingGraph(format);
        graph._lifetime = GCHandle.Alloc(graph);
        try
        {
            graph.Initialize(cuda, path, createFile);
            return graph;
        }
        catch (Exception startup)
        {
            try
            {
                graph.Dispose();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Linux encoder startup and native cleanup failed; resources remain retained.", startup, cleanup);
            }

            throw;
        }
    }

    /// <summary>Queues one device frame at its presentation time; a refused push is latched as the graph's failure.</summary>
    /// <param name="frame">The device frame; GStreamer takes one native reference to it.</param>
    /// <param name="timestamp">Its presentation time in nanoseconds.</param>
    /// <param name="duration">Its duration in nanoseconds.</param>
    internal void Push(CudaFrame frame, ulong timestamp, ulong duration)
    {
        if (_streamEnded)
        {
            throw new InvalidOperationException("The Linux recording stream has ended.");
        }

        try
        {
            RequireFlow(ServiceLookup.Get<IGstMedia>().PushCudaFrame(_source, frame, ServiceLookup.Get<ICudaDriver>(), timestamp, duration), "queue a CUDA frame");
            CheckErrors();
        }
        catch (Exception error)
        {
            _failure ??= error;
            throw;
        }
    }

    /// <summary>Ends the video input stream once.</summary>
    internal void EndVideo()
    {
        CheckErrors();
        if (!_streamEnded)
        {
            RequireFlow(ServiceLookup.Get<IGstMedia>().EndStream(_source), "end the input stream");
            _streamEnded = true;
        }
    }

    /// <summary>
    /// Waits for the muxer's end of stream, then stops native processing and, before the file closes, skips the AAC
    /// encoder's start delay in it (<see cref="AudioPrimingSkip"/>); the caller bounds the wait.
    /// </summary>
    internal void WaitForEnd()
    {
        if (!_endReceived)
        {
            nint message = ServiceLookup.Get<IGstMedia>().PopMessage(_bus, Unbounded, EndMessage | ErrorMessage);
            if (message == 0)
            {
                throw new InvalidOperationException("The Linux MP4 muxer stopped without an end of stream.");
            }

            ConsumeMessage(message);
        }

        // The muxer has written its last header only once the pipeline is NULL; the file stays open for the edit, which a
        // failed recording does not get, so its own failure is the one reported.
        ReleasePipeline();
        try
        {
            if (_file is not null && (_failure ?? _cuda?.ReleaseFailure) is null)
            {
                ServiceLookup.Get<AudioPrimingSkip>()(_file, GstAudioBranch.EncoderDelayFrames, _format.AudioSampleRate);
            }
        }
        finally
        {
            StopPipeline();
        }

        CheckErrors();
    }

    /// <summary>Throws the graph's latched failure, a CUDA release failure, or the bus's pending error.</summary>
    internal void CheckErrors()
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
        while ((message = ServiceLookup.Get<IGstMedia>().PopMessage(_bus, 0, EndMessage | ErrorMessage)) != 0)
        {
            ConsumeMessage(message);
        }
    }

    /// <summary>Stops native processing; a failure leaves the pipeline, the file handle and the self-root retained.</summary>
    internal void StopPipeline()
    {
        ReleasePipeline();
        _encoder?.Dispose();
        _encoder = null;
        _file?.Dispose();
        _file = null;
    }

    private static void RequireFlow(int flow, string operation)
    {
        if (flow != 0)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"GStreamer could not {operation}; flow status {flow}."));
        }
    }

    private static InvalidOperationException ReadError(nint message) =>
        new(ServiceLookup.Get<IGstMedia>().ErrorText(message) ?? "The native hardware encoding pipeline failed.");

    private static void LinkAudioBranch(nint[] audio, nint muxer)
    {
        for (int index = 0; index < audio.Length; index++)
        {
            nint next = index + 1 < audio.Length ? audio[index + 1] : muxer;
            if (!ServiceLookup.Get<IGstMedia>().Link(audio[index], next))
            {
                GstElementSpec element = GstAudioBranch.Elements[index];
                throw new NotSupportedException($"The recording's audio track cannot link {element.Factory} to {(index + 1 < audio.Length ? GstAudioBranch.Elements[index + 1].Factory : "mp4mux")}.");
            }
        }
    }

    // Sets the pipeline to NULL and releases it and its bus; a failure leaves them retained.
    private void ReleasePipeline()
    {
        if (_pipeline != 0)
        {
            // A native worker must never write through a recycled descriptor.
            SetStateAndWait(NullState);
            if (_bus != 0)
            {
                ServiceLookup.Get<IGstMedia>().Release(_bus);
                _bus = 0;
            }

            ServiceLookup.Get<IGstMedia>().Release(_pipeline);
            _pipeline = 0;
            _source = 0;
        }
    }

    private void Initialize(LinuxCudaContext cuda, string path, Func<string, SafeFileHandle> createFile)
    {
        _cuda = cuda;
        _encoder = GstHardwareEncoder.Create(_cuda, _format.Width, _format.Height, _format.FramesPerSecond);
        HardwareEncoder = _encoder.FactoryName;
        _pipeline = ServiceLookup.Get<IGstMedia>().NewPipeline("denice-video-recording");
        if (_pipeline == 0)
        {
            throw new InvalidOperationException("GStreamer could not create the recording pipeline.");
        }

        _bus = ServiceLookup.Get<IGstMedia>().Bus(_pipeline);
        if (_bus == 0 || !ServiceLookup.Get<IGstMedia>().AddToPipeline(_pipeline, _encoder.Element))
        {
            throw new InvalidOperationException("GStreamer could not retain the hardware encoder in its pipeline.");
        }

        _source = Add("appsrc", "libgstapp.so", "compositor-input");
        nint parser = Add("h264parse", "libgstvideoparsersbad.so", "video-parser");

        // mp4mux interleaves its tracks: it takes encoded video only as far as the audio reaches. Without this queue the
        // encoder's output waited on the muxer, its five tasks stayed busy and its CUDA input frames were never released
        // ("No available task, waiting for release"), so the recording refused new frames and its finalization could
        // never finish. Encoded frames wait here, in system memory, for up to the queue's default second instead.
        nint encodedVideo = Add("queue", "libgstcoreelements.so", "encoded-video-queue");
        nint muxer = Add("mp4mux", "libgstisomp4.so", "recording-muxer");
        nint sink = Add("fdsink", "libgstcoreelements.so", "recording-output");

        // The audio track is part of every recording: an element it cannot have fails the start, before the file exists.
        nint[] audio = AddAudioBranch();
        ConfigureInput();
        ConfigureAudioInput(audio[0]);
        AudioSource = audio[0];
        ServiceLookup.Get<IGstMedia>().SetUInt(_encoder.Element, "bframes", 0);
        ServiceLookup.Get<IGstMedia>().SetUInt(_encoder.Element, "rc-lookahead", 0);
        ServiceLookup.Get<IGstMedia>().SetBoolean(sink, "sync", false);
        ServiceLookup.Get<IGstMedia>().SetBoolean(sink, "async", false);
        _file = createFile(path);

        // fdsink takes the descriptor; this owner keeps the file open until the native pipeline is NULL and released.
        IGstMedia media = ServiceLookup.Get<IGstMedia>();
        media.SetFileDescriptor(sink, "fd", _file);
        if (!media.Link(_source, _encoder.Element)
            || !media.Link(_encoder.Element, parser)
            || !media.Link(parser, encodedVideo)
            || !media.Link(encodedVideo, muxer)
            || !media.Link(muxer, sink))
        {
            throw new NotSupportedException("The selected hardware elements cannot negotiate the requested recording pipeline.");
        }

        LinkAudioBranch(audio, muxer);

        SetStateAndWait(ReadyState);
        _encoder.RequireContext(_cuda);
        if (!ServiceLookup.Get<IGstMedia>().SetState(_pipeline, PlayingState))
        {
            CheckErrors();
            throw new InvalidOperationException("The Linux recording pipeline could not start.");
        }
    }

    private nint Add(string factory, string plugin, string name)
    {
        nint element = ServiceLookup.Get<IGstMedia>().CreateElement(factory, plugin, name);
        if (!ServiceLookup.Get<IGstMedia>().AddToPipeline(_pipeline, element))
        {
            ServiceLookup.Get<IGstMedia>().Release(element);
            throw new InvalidOperationException("GStreamer could not add " + factory + " to the recording pipeline.");
        }

        return element;
    }

    private nint[] AddAudioBranch()
    {
        IReadOnlyList<GstElementSpec> elements = GstAudioBranch.Elements;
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
                throw GstAudioBranch.StartFailure(element, exception);
            }
        }

        return added;
    }

    private void ConfigureInput()
    {
        if (!ServiceLookup.Get<IGstMedia>().ConfigureLiveSource(_source, GstHardwareEncoder.InputCaps(_format.Width, _format.Height, _format.FramesPerSecond), _format.MaximumQueuedFrames))
        {
            throw new InvalidOperationException("GStreamer could not describe the recording input caps.");
        }
    }

    // The audio track bounds its own queue, so its appsrc holds whatever it is given.
    private void ConfigureAudioInput(nint source)
    {
        if (!ServiceLookup.Get<IGstMedia>().ConfigureLiveSource(source, GstAudioBranch.Caps(_format.AudioSampleRate, _format.AudioChannels), 0))
        {
            throw new InvalidOperationException("GStreamer could not parse the recording audio caps.");
        }
    }

    private void ConsumeMessage(nint message)
    {
        try
        {
            uint type = ServiceLookup.Get<IGstMedia>().MessageType(message);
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
            ServiceLookup.Get<IGstMedia>().ReleaseMessage(message);
        }
    }

    private void SetStateAndWait(int state)
    {
        if (!ServiceLookup.Get<IGstMedia>().SetState(_pipeline, state))
        {
            throw new InvalidOperationException("The Linux media pipeline rejected its requested state.");
        }

        // SetState itself can block synchronously; this timeout only bounds the subsequent query.
        int result = ServiceLookup.Get<IGstMedia>().GetState(_pipeline, out int current, StateTimeout);
        if (result is 0 or 2 || current != state)
        {
            throw new InvalidOperationException("The Linux media pipeline did not complete its requested state transition.");
        }
    }
}
