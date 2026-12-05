// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;
using Denice.Desktop.Recording;
using SharpGen.Runtime;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// The Windows hardware H.264/AAC MP4 encoder for the shared <see cref="RecordingPipeline"/>: one Media Foundation sink
/// writer (<see cref="ISinkWriter"/>) with GPU video and 16-bit PCM audio (production-audio-core). Its own parts are only
/// what differs on Windows: a frame is captured by converting the presented D3D11 composition to a new NV12 texture;
/// readiness is a free slot of the eight GPU samples the encoder may hold; frame and sample times are 100 ns units; the AAC
/// input takes 16-bit PCM; and Media Foundation must select a hardware encoder. Media Foundation failures become
/// <see cref="RecordingException"/>. It is made by the registered <see cref="VideoEncoderMaker"/>, and reaches the sink
/// writer, the GPU textures, the Media Foundation session and its audio input through the lookup; it holds only their plain
/// state.
/// </summary>
internal sealed class WindowsVideoEncoder : IVideoEncoder
{
    /// <summary>The GPU video samples the encoder may hold at once.</summary>
    internal const int Capacity = 8;

    private const long TicksPerSecond = 10_000_000;
    private readonly Func<GpuTextureState> _presentation;
    private readonly uint _width;
    private readonly uint _height;
    private WindowsVideoConverter? _converter;
    private SinkWriterState? _writer;
    private GpuTextureState? _held;
    private IDisposable? _session;
    private int _videoStream;
    private int _audioStream;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="WindowsVideoEncoder"/> class; <see cref="Start"/> opens it.</summary>
    /// <param name="presentation">Returns the presented composition texture a frame captures.</param>
    /// <param name="width">The even encoded width.</param>
    /// <param name="height">The even encoded height.</param>
    internal WindowsVideoEncoder(Func<GpuTextureState> presentation, uint width, uint height)
    {
        _presentation = presentation ?? throw new ArgumentNullException(nameof(presentation));
        _width = width;
        _height = height;
    }

    /// <summary>Gets the hardware encoder's device link from its MFT attributes.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <inheritdoc />
    /// <remarks>Each read makes a new input over this encoder's audio stream; the recording reads it once, at its start.</remarks>
    public IAudioTrackInput Audio => ServiceLookup.Get<AudioInputMaker>()(WriteAudio, EndAudio);

    /// <inheritdoc />
    public bool IsReadyForVideo => Slots.CurrentCount > 0;

    /// <inheritdoc />
    public string Readiness => string.Create(CultureInfo.InvariantCulture, $"video samples held by Media Foundation {Capacity - Slots.CurrentCount}/{Capacity}");

    /// <summary>Gets the writer's video sample capacity, which the writer owns.</summary>
    private SemaphoreSlim Slots => ServiceLookup.Get<ISinkWriter>().SampleSlots(_writer!);

    /// <summary>Does nothing: every Media Foundation failure surfaces from the call that met it.</summary>
    public void ThrowIfFailed()
    {
        // Media Foundation reports each failure from the call that met it; the writer keeps no failure state.
    }

    /// <inheritdoc />
    public void CaptureAndSubmit(long frameIndex, int fps)
    {
        // Capacity is reserved before a GPU texture is allocated, so delayed native consumers cannot collect an unbounded
        // number of conversion surfaces.
        ReserveSlot();
        GpuTextureState converted;
        try
        {
            converted = _converter!.Convert(_presentation());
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

        if (_held is not null)
        {
            ServiceLookup.Get<IGpuTexture>().Release(_held);
        }

        _held = converted;
        Write(converted, frameIndex, fps);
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
        // The sink writer has no cancel: an unfinalized writer is released by Dispose.
    }

    /// <summary>Releases the writer, the held frame, the converter and the Media Foundation session.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_writer is not null)
        {
            ServiceLookup.Get<ISinkWriter>().Release(_writer);
        }

        if (_held is not null)
        {
            ServiceLookup.Get<IGpuTexture>().Release(_held);
        }

        _converter?.Dispose();

        // The session closes only on the thread that opened it; it throws on any other thread.
        _session?.Dispose();
    }

    /// <summary>
    /// Opens a new encoder for an unused output path without a software fallback: the calling thread's Media Foundation
    /// session (the registered <see cref="MediaSessionMaker"/>), the converter and the sink writer on the compositor's
    /// device. A failure releases what was opened.
    /// </summary>
    /// <param name="encoder">The encoder, as made.</param>
    /// <param name="path">The new MP4 destination.</param>
    /// <param name="device">The compositor's multithread-protected hardware device, borrowed; it outlives the encoder.</param>
    /// <returns>The started encoder.</returns>
    internal static WindowsVideoEncoder Start(WindowsVideoEncoder encoder, string path, GpuDeviceState device)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        ArgumentNullException.ThrowIfNull(device);
        try
        {
            encoder.Initialize(path, device);
            return encoder;
        }
        catch
        {
            encoder.Dispose();
            throw;
        }
    }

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

    private void WriteAudio(short[] samples, int frames, long position) => WriteAudioSamples(_writer!, _audioStream, samples, frames, position);

    private void EndAudio() => Native(() => ServiceLookup.Get<ISinkWriter>().EndSegment(_writer!, _audioStream), "Media Foundation could not end the audio stream");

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
