// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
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
/// <see cref="RecordingException"/>.
/// </summary>
internal sealed class WindowsVideoEncoder : IVideoEncoder
{
    /// <summary>The GPU video samples the encoder may hold at once.</summary>
    internal const int Capacity = 8;

    private const long TicksPerSecond = 10_000_000;
    private readonly Func<IGpuTexture> _presentation;
    private readonly uint _width;
    private readonly uint _height;
    private readonly TimeProvider _clock;
    private WindowsAudioInput? _audio;
    private WindowsVideoConverter? _converter;
    private ISinkWriter? _writer;
    private IGpuTexture? _held;
    private IDisposable? _session;
    private int _videoStream;
    private int _audioStream;
    private bool _disposed;

    private WindowsVideoEncoder(Func<IGpuTexture> presentation, uint width, uint height, TimeProvider clock)
    {
        _presentation = presentation;
        _width = width;
        _height = height;
        _clock = clock;
    }

    /// <summary>Gets the hardware encoder's device link from its MFT attributes.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <inheritdoc />
    public IAudioTrackInput Audio => _audio!;

    /// <inheritdoc />
    public bool IsReadyForVideo => Slots.CurrentCount > 0;

    /// <inheritdoc />
    public string Readiness => string.Create(CultureInfo.InvariantCulture, $"video samples held by Media Foundation {Capacity - Slots.CurrentCount}/{Capacity}");

    /// <summary>Gets the writer's video sample capacity, which the writer owns.</summary>
    private SemaphoreSlim Slots => _writer!.SampleSlots;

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
        IGpuTexture converted;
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

        _held?.Dispose();
        _held = converted;
        Write(converted, frameIndex, fps);
    }

    /// <inheritdoc />
    public void SubmitHeld(long frameIndex, int fps)
    {
        IGpuTexture held = _held ?? throw new RecordingException("No captured frame is held.");
        ReserveSlot();
        Write(held, frameIndex, fps);
    }

    /// <inheritdoc />
    public void EndVideo() => Native(() => _writer!.EndSegment(_videoStream), "Media Foundation could not end the video stream");

    /// <inheritdoc />
    public bool FinishWriting()
    {
        Native(_writer!.FinalizeFile, "Media Foundation could not finalize the recording");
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
        _writer?.Dispose();
        _held?.Dispose();
        _converter?.Dispose();

        // The session closes only on the thread that opened it; it throws on any other thread.
        _session?.Dispose();
    }

    /// <summary>Creates a hardware encoder for an unused output path without a software fallback.</summary>
    /// <param name="path">The new MP4 destination.</param>
    /// <param name="device">The compositor's multithread-protected hardware device, borrowed; it outlives the encoder.</param>
    /// <param name="width">The even encoded width.</param>
    /// <param name="height">The even encoded height.</param>
    /// <param name="clock">The injected scheduling clock.</param>
    /// <param name="presentation">Returns the presented composition texture a frame captures.</param>
    /// <returns>The started encoder.</returns>
    internal static WindowsVideoEncoder Create(string path, IGpuDevice device, uint width, uint height, TimeProvider clock, Func<IGpuTexture> presentation) =>
        Create(path, device, width, height, clock, presentation, MfNative.OpenSession, (destination, gpu, capacity) => SinkWriter.Create(destination, gpu, capacity, clock));

    /// <summary>Creates a hardware encoder over the given Media Foundation session and sink writer factories.</summary>
    /// <param name="path">The new MP4 destination.</param>
    /// <param name="device">The compositor's hardware device, borrowed; it outlives the encoder.</param>
    /// <param name="width">The even encoded width.</param>
    /// <param name="height">The even encoded height.</param>
    /// <param name="clock">The injected scheduling clock.</param>
    /// <param name="presentation">Returns the presented composition texture a frame captures.</param>
    /// <param name="sessions">Opens the calling thread's Media Foundation session.</param>
    /// <param name="writers">Creates the sink writer for the destination on the device with the given sample capacity.</param>
    /// <returns>The started encoder.</returns>
    internal static WindowsVideoEncoder Create(string path, IGpuDevice device, uint width, uint height, TimeProvider clock, Func<IGpuTexture> presentation, Func<IDisposable> sessions, Func<string, IGpuDevice, int, ISinkWriter> writers)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(presentation);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(writers);
        var encoder = new WindowsVideoEncoder(presentation, width, height, clock);
        try
        {
            encoder.Initialize(path, device, sessions, writers);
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
    internal static int AddAudioStream(ISinkWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        try
        {
            return writer.AddAudioStream(RecordingAudioTimeline.SampleRate, AudioTrack.Channels);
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
    internal static void WriteAudioSamples(ISinkWriter writer, int stream, short[] samples, int frames, long position)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(samples);
        int count = checked(frames * AudioTrack.Channels);
        long time = SampleTime(position, RecordingAudioTimeline.SampleRate);
        long duration = SampleTime(position + frames, RecordingAudioTimeline.SampleRate) - time;
        try
        {
            writer.WriteAudio(stream, samples, count, time, duration);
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

    private void Initialize(string path, IGpuDevice device, Func<IDisposable> sessions, Func<string, IGpuDevice, int, ISinkWriter> writers)
    {
        _session = sessions();
        if (!device.IsMultithreadProtected)
        {
            throw new InvalidOperationException("Media Foundation requires the shared D3D11 device to be multithread protected.");
        }

        _converter = WindowsVideoConverter.Create(device, _width, _height, _clock);
        _writer = writers(path, device, Capacity);
        _videoStream = _writer.AddVideoStream(_width, _height, FrameClock.DefaultFramesPerSecond);
        _audioStream = AddAudioStream(_writer);
        _audio = WindowsAudioInput.Create(WriteAudio, EndAudio);
        _writer.BeginWriting();
        RequireHardwareEncoder();
    }

    private void WriteAudio(short[] samples, int frames, long position) => WriteAudioSamples(_writer!, _audioStream, samples, frames, position);

    private void EndAudio() => Native(() => _writer!.EndSegment(_audioStream), "Media Foundation could not end the audio stream");

    private void RequireHardwareEncoder()
    {
        EncoderSelection selection = _writer!.DescribeEncoder(_videoStream);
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

    private void Write(IGpuTexture texture, long frameIndex, int fps)
    {
        long time = SampleTime(frameIndex, fps);
        long duration = SampleTime(frameIndex + 1, fps) - time;

        // The writer returns the reserved slot exactly once: when the encoder releases the sample, or at once if it was not
        // tracked.
        Native(() => _writer!.WriteVideo(_videoStream, texture, time, duration), "Media Foundation rejected a video sample");
    }
}
