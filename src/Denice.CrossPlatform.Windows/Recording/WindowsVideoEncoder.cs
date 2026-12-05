// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SharpGen.Runtime;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// The Windows hardware H.264/AAC MP4 encoder for the shared <see cref="RecordingPipeline"/>: one Media Foundation sink
/// writer (<see cref="ISinkWriter"/>) with GPU video and 16-bit PCM audio (production-audio-core). Its own parts are only
/// what differs on Windows: a frame is captured by submitting a conversion of the presented D3D11 composition to a new NV12
/// texture on the window's draw device, without waiting, and the capture has finished once the window's frame signal has
/// passed its frame; readiness is a free slot of the eight GPU samples the encoder may hold, counting the captures still
/// pending; frame and sample times are 100 ns units; the AAC
/// input takes 16-bit PCM; and Media Foundation must select a hardware encoder. Media Foundation failures become
/// <see cref="RecordingException"/>. It is registered once per process; the run starts it (<see cref="Start"/>) on the
/// registered window's compositor device, and the recording pipeline closes it (<see cref="Close"/>), after which it may
/// start again. It reaches the sink writer, the GPU textures and the Media Foundation session through the lookup, and holds
/// only their plain state. It is also its own AAC track input (<see cref="Audio"/>): each planned block reaches the Media
/// Foundation AAC encoder as interleaved 16-bit PCM (<see cref="Pcm16"/>), the encoder's input format (the sink writer's
/// converters are disabled); the sink writer queues every write and applies its own backpressure, so the input is always
/// ready.
/// </summary>
internal sealed class WindowsVideoEncoder : IVideoEncoder, IAudioTrackInput
{
    /// <summary>The GPU video samples the encoder may hold at once.</summary>
    internal const int Capacity = 8;

    private const long TicksPerSecond = 10_000_000;
    private readonly Queue<(long Frame, GpuTextureState Texture)> _captures = new();
    private uint _width;
    private uint _height;
    private WindowsVideoConverter? _converter;
    private SinkWriterState? _writer;
    private GpuTextureState? _held;
    private IDisposable? _session;
    private int _videoStream;
    private int _audioStream;
    private short[] _pcm = [];

    /// <summary>Initializes a new instance of the <see cref="WindowsVideoEncoder"/> class, closed; <see cref="Start"/> opens it.</summary>
    internal WindowsVideoEncoder()
    {
    }

    /// <summary>Gets the hardware encoder's device link from its MFT attributes.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <inheritdoc />
    /// <remarks>The encoder is its own input, valid between <see cref="Start"/> and <see cref="Close"/>.</remarks>
    public IAudioTrackInput Audio => this;

    /// <inheritdoc />
    public bool IsReadyForVideo => Slots.CurrentCount > 0;

    /// <inheritdoc />
    public string Readiness => string.Create(CultureInfo.InvariantCulture, $"video samples held by Media Foundation {Capacity - Slots.CurrentCount}/{Capacity}");

    /// <inheritdoc />
    bool IAudioTrackInput.IsReady => true;

    /// <summary>Gets the registered window's open compositor, whose device the encoder shares and whose presentation it records.</summary>
    private static WindowsGpuContext Compositor =>
        (ServiceLookup.Get<IDesktopWindow>() as WindowsDesktopWindow ?? throw new InvalidOperationException("The encoder records the Windows desktop window.")).Gpu;

    /// <summary>Gets the writer's video sample capacity, which the writer owns.</summary>
    private SemaphoreSlim Slots => ServiceLookup.Get<ISinkWriter>().SampleSlots(_writer!);

    /// <summary>Does nothing: every Media Foundation failure surfaces from the call that met it.</summary>
    public void ThrowIfFailed()
    {
        // Media Foundation reports each failure from the call that met it; the writer keeps no failure state.
    }

    /// <inheritdoc />
    /// <remarks>
    /// The capture's slot is reserved before its GPU texture is allocated, so delayed native consumers cannot collect an
    /// unbounded number of conversion surfaces; it stays reserved until the encoder releases the sample.
    /// </remarks>
    public void Capture(long frameIndex)
    {
        ReserveSlot();
        GpuTextureState converted;
        try
        {
            converted = _converter!.Convert(Compositor.Presentation);
        }
        catch (Exception exception) when (exception is IOException or SharpGenException)
        {
            _ = Slots.Release();
            throw new RecordingException(exception.Message, exception);
        }
        catch
        {
            _ = Slots.Release();
            throw;
        }

        _captures.Enqueue((frameIndex, converted));
    }

    /// <inheritdoc />
    public bool IsCaptured(long frameIndex) => ServiceLookup.Get<IDesktopWindow>().CompletedFrames > frameIndex;

    /// <inheritdoc />
    /// <remarks>The capture's reserved slot goes with its sample; the texture stays the held frame.</remarks>
    public void Submit(long frameIndex, int fps)
    {
        if (!_captures.TryPeek(out (long Frame, GpuTextureState Texture) capture) || capture.Frame != frameIndex)
        {
            throw new RecordingException("The frame handed to the encoder is not its oldest capture.");
        }

        _ = _captures.Dequeue();
        if (_held is not null)
        {
            ServiceLookup.Get<IGpuTexture>().Release(_held);
        }

        _held = capture.Texture;
        Write(capture.Texture, frameIndex, fps);
    }

    /// <inheritdoc />
    public void SubmitHeld(long frameIndex, int fps)
    {
        GpuTextureState held = _held ?? throw new RecordingException("No captured frame is held.");
        ReserveSlot();
        Write(held, frameIndex, fps);
    }

    /// <inheritdoc />
    public void EndVideo() => Native(() => ServiceLookup.Get<ISinkWriter>().EndSegment(_writer!, _videoStream), "Media Foundation could not end the video stream");

    /// <inheritdoc />
    public bool FinishWriting()
    {
        Native(() => ServiceLookup.Get<ISinkWriter>().FinalizeFile(_writer!), "Media Foundation could not finalize the recording");
        return true;
    }

    /// <summary>Leaves an empty recording unfinalized; Media Foundation has nothing to cancel.</summary>
    public void Cancel()
    {
        // The sink writer has no cancel: an unfinalized writer is released by Close.
    }

    /// <inheritdoc />
    /// <remarks>
    /// Opens the encoder for an unused output path without a software fallback: the calling thread's Media Foundation
    /// session (the registered <see cref="MediaSessionMaker"/>), the converter and the sink writer on the registered
    /// window's compositor device, which is borrowed and outlives the recording. A failure releases what was opened.
    /// </remarks>
    public void Start(string path, SKSizeI size)
    {
        if (_session is not null)
        {
            throw new InvalidOperationException("The encoder has already started.");
        }

        _width = (uint)size.Width;
        _height = (uint)size.Height;
        try
        {
            Initialize(path, Compositor.Device);
        }
        catch
        {
            Close();
            throw;
        }
    }

    /// <summary>
    /// Releases the writer, the pending captures, the held frame, the converter and the Media Foundation session; the next
    /// <see cref="Start"/> opens them again.
    /// </summary>
    public void Close()
    {
        if (_writer is not null)
        {
            ServiceLookup.Get<ISinkWriter>().Release(_writer);
            _writer = null;
        }

        while (_captures.TryDequeue(out (long Frame, GpuTextureState Texture) capture))
        {
            ServiceLookup.Get<IGpuTexture>().Release(capture.Texture);
        }

        if (_held is not null)
        {
            ServiceLookup.Get<IGpuTexture>().Release(_held);
            _held = null;
        }

        _converter?.Dispose();
        _converter = null;

        // The session closes only on the thread that opened it; it throws on any other thread.
        IDisposable? session = _session;
        _session = null;
        session?.Dispose();
        Name = string.Empty;
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <inheritdoc />
    void IAudioTrackInput.Write(float[] interleaved, int frames, long samplePosition)
    {
        int count = Pcm16.Convert(interleaved, frames, ref _pcm);

        // The native write copies the samples before it returns, so the conversion buffer is reused.
        WriteAudioSamples(_writer!, _audioStream, _pcm, count / AudioTrack.Channels, samplePosition);
    }

    /// <inheritdoc />
    void IAudioTrackInput.End() => Native(() => ServiceLookup.Get<ISinkWriter>().EndSegment(_writer!, _audioStream), "Media Foundation could not end the audio stream");

    /// <summary>
    /// Adds the recording's AAC track, 48 kHz stereo at 128 kbit/s from 16-bit PCM input, to a sink writer before it begins
    /// writing. A track that cannot be created fails the recording's start with an error naming it: there is no video-only
    /// fallback.
    /// </summary>
    /// <param name="writer">The sink writer.</param>
    /// <returns>The audio stream index.</returns>
    /// <exception cref="RecordingException">Media Foundation cannot create the AAC track.</exception>
    internal static int AddAudioStream(SinkWriterState writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        try
        {
            return ServiceLookup.Get<ISinkWriter>().AddAudioStream(writer, RecordingAudioTimeline.SampleRate, AudioTrack.Channels);
        }
        catch (SharpGenException exception)
        {
            throw new RecordingException($"Recording could not start: Media Foundation could not create the AAC audio track (48 kHz stereo): {exception.Message}", exception);
        }
    }

    /// <summary>Writes interleaved 16-bit stereo PCM to a sink writer's audio stream at its sample position.</summary>
    /// <param name="writer">The sink writer.</param>
    /// <param name="stream">The audio stream index.</param>
    /// <param name="samples">The interleaved samples; only the first <paramref name="frames"/> frames are written.</param>
    /// <param name="frames">The sample frames.</param>
    /// <param name="position">The first sample position on the recording's 48 kHz timeline.</param>
    /// <exception cref="RecordingException">Media Foundation rejected the samples.</exception>
    internal static void WriteAudioSamples(SinkWriterState writer, int stream, short[] samples, int frames, long position)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(samples);
        int count = checked(frames * AudioTrack.Channels);
        long time = SampleTime(position, RecordingAudioTimeline.SampleRate);
        long duration = SampleTime(position + frames, RecordingAudioTimeline.SampleRate) - time;
        try
        {
            ServiceLookup.Get<ISinkWriter>().WriteAudio(writer, stream, samples, count, time, duration);
        }
        catch (SharpGenException exception)
        {
            throw new RecordingException("Media Foundation rejected recorded audio: " + exception.Message, exception);
        }
    }

    /// <summary>Gets a timeline position's media time in 100 ns units, rounded down; a sample lasts until the next one's time.</summary>
    /// <param name="position">The position on the timeline.</param>
    /// <param name="rate">The timeline's positions per second.</param>
    /// <returns>The media time.</returns>
    internal static long SampleTime(long position, int rate) => checked(position * TicksPerSecond / rate);

    private static void Native(Action step, string failure)
    {
        try
        {
            step();
        }
        catch (SharpGenException exception)
        {
            throw new RecordingException($"{failure}: {exception.Message}", exception);
        }
    }

    private void Initialize(string path, GpuDeviceState device)
    {
        _session = ServiceLookup.Get<MediaSessionMaker>()();
        if (!ServiceLookup.Get<IGpuDevice>().IsMultithreadProtected(device))
        {
            throw new InvalidOperationException("Media Foundation requires the shared D3D11 device to be multithread protected.");
        }

        _converter = WindowsVideoConverter.Create(device, _width, _height);
        ISinkWriter writers = ServiceLookup.Get<ISinkWriter>();
        _writer = writers.Create(path, device, Capacity);
        _videoStream = writers.AddVideoStream(_writer, _width, _height, FrameClock.DefaultFramesPerSecond);
        _audioStream = AddAudioStream(_writer);
        writers.BeginWriting(_writer);
        RequireHardwareEncoder();
    }

    private void RequireHardwareEncoder()
    {
        EncoderSelection selection = ServiceLookup.Get<ISinkWriter>().DescribeEncoder(_writer!, _videoStream);
        if (!selection.IsVideoEncoder)
        {
            throw new PlatformNotSupportedException("Media Foundation did not select the requested video encoder.");
        }

        Name = selection.HardwareLink;
        if (string.IsNullOrEmpty(Name))
        {
            throw new PlatformNotSupportedException("Media Foundation selected a software H.264 encoder.");
        }
    }

    private void ReserveSlot()
    {
        if (!Slots.Wait(0))
        {
            throw new RecordingException("The hardware encoder retains all eight GPU video samples.");
        }
    }

    private void Write(GpuTextureState texture, long frameIndex, int fps)
    {
        long time = SampleTime(frameIndex, fps);
        long duration = SampleTime(frameIndex + 1, fps) - time;

        // The writer returns the reserved slot exactly once: when the encoder releases the sample, or at once if it was not
        // tracked.
        Native(() => ServiceLookup.Get<ISinkWriter>().WriteVideo(_writer!, _videoStream, texture, time, duration), "Media Foundation rejected a video sample");
    }
}
