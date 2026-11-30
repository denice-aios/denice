// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.CrossPlatform.Recording;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;
using SharpGen.Runtime;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// Encodes GPU video through a hardware H.264 MFT and the browser's mixed audio as an AAC track on the same sink writer
/// (production-audio-core). Audio packets are placed on the shared <see cref="RecordingAudioTimeline"/> from the
/// recording's origin; while no browser audio stream is active, video time is recorded as silence. It owns the recording's
/// decisions (stream order, increasing frame slots, held-frame fill, the bounded sample capacity and its timeout, the
/// hardware-encoder requirement, error wording, the owning thread) and reaches the encoder only through
/// <see cref="ISinkWriter"/> and the converter, so the logic runs against fakes on any machine.
/// </summary>
internal sealed class WindowsVideoRecorder : IRecorderAudio, IDisposable
{
    /// <summary>The GPU video samples the encoder may hold at once.</summary>
    internal const int Capacity = 8;

    /// <summary>The recording frame rate.</summary>
    internal const int FramesPerSecond = 60;

    private const long TicksPerSecond = 10_000_000;
    private static readonly TimeSpan SlotTimeout = TimeSpan.FromSeconds(10);
    [SuppressMessage("Usage", "CA2213", Justification = "The sink writer's sample release disposes the semaphore after native callback ownership ends; Dispose disposes it only when no writer was created.")]
    private readonly SemaphoreSlim _slots = new(Capacity, Capacity);
    private readonly Thread _thread = Thread.CurrentThread;
    private readonly TimeProvider _clock;
    private readonly uint _width;
    private readonly uint _height;
    private readonly RecordingAudioTimeline _audioTimeline;
    private AudioTrack? _audio;
    private WindowsVideoConverter? _converter;
    private ISinkWriter? _writer;
    private IGpuTexture? _previous;
    private int _videoStream;
    private int _audioStream;
    private IDisposable? _session;
    private bool _disposed;
    private bool _finished;
    private long _nextFrame;

    private WindowsVideoRecorder(uint width, uint height, TimeProvider clock)
    {
        _clock = clock;
        _width = width;
        _height = height;
        _audioTimeline = RecordingAudioTimeline.Create(() => clock.GetElapsedTime(OriginTimestamp));
    }

    /// <summary>Gets the monotonic origin shared by video frame slots and audio.</summary>
    internal long OriginTimestamp { get; private set; }

    /// <summary>Gets the number of encoded samples, including repeated frames.</summary>
    internal long FramesWritten => _nextFrame;

    /// <summary>Gets the audio sample frames written to the AAC track, silence included.</summary>
    internal long AudioFramesWritten => _audio?.WrittenPosition ?? 0;

    /// <summary>Gets the hardware encoder's device link from its MFT attributes.</summary>
    internal string HardwareEncoder { get; private set; } = string.Empty;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        RequireThread();
        _disposed = true;
        if (_writer is null)
        {
            _slots.Dispose();
        }
        else
        {
            // The writer's sample release disposes the semaphore once native ownership of every sample has ended.
            _writer.Dispose();
        }

        _previous?.Dispose();
        _converter?.Dispose();
        _session?.Dispose();
    }

    /// <inheritdoc />
    public void BeginAudioStream()
    {
        RequireThread();
        _audioTimeline.BeginStream();
    }

    /// <inheritdoc />
    public void EndAudioStream()
    {
        RequireThread();
        _audioTimeline.EndStream();
    }

    /// <inheritdoc />
    public void AppendAudio(nint planarFloatPointers, int channels, int frames, int sampleRate, long ptsMilliseconds)
    {
        RequireThread();
        if (_disposed || _finished || _audio is null)
        {
            return;
        }

        long position = _audioTimeline.Place(ptsMilliseconds, frames, sampleRate);
        try
        {
            _audio.Append(planarFloatPointers, channels, frames, sampleRate, position);
            _audioTimeline.Advance(position, frames);
        }
        catch (IOException exception)
        {
            throw new IOException($"{exception.Message} {RecordingAudioTimeline.DescribePacket(channels, frames, sampleRate, ptsMilliseconds, position)}. {_audioTimeline.Describe()}", exception);
        }
    }

    /// <summary>Creates a video encoder for an unused output path without a software fallback.</summary>
    /// <param name="path">The new MP4 destination.</param>
    /// <param name="device">The compositor's multithread-protected hardware device, borrowed; it outlives the recorder.</param>
    /// <param name="width">The even encoded width.</param>
    /// <param name="height">The even encoded height.</param>
    /// <param name="clock">The injected scheduling clock.</param>
    /// <returns>The encoder lifetime owner.</returns>
    internal static WindowsVideoRecorder Create(string path, IGpuDevice device, uint width, uint height, TimeProvider clock) =>
        Create(path, device, width, height, clock, MfNative.OpenSession, (destination, gpu, slots) => SinkWriter.Create(destination, gpu, slots, clock));

    /// <summary>Creates a video encoder over the given Media Foundation session and sink writer factories.</summary>
    /// <param name="path">The new MP4 destination.</param>
    /// <param name="device">The compositor's hardware device, borrowed; it outlives the recorder.</param>
    /// <param name="width">The even encoded width.</param>
    /// <param name="height">The even encoded height.</param>
    /// <param name="clock">The injected scheduling clock.</param>
    /// <param name="sessions">Opens the calling thread's Media Foundation session.</param>
    /// <param name="writers">Creates the sink writer for the destination on the device, given the sample capacity semaphore.</param>
    /// <returns>The encoder lifetime owner.</returns>
    internal static WindowsVideoRecorder Create(string path, IGpuDevice device, uint width, uint height, TimeProvider clock, Func<IDisposable> sessions, Func<string, IGpuDevice, SemaphoreSlim, ISinkWriter> writers)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(writers);
        var recorder = new WindowsVideoRecorder(width, height, clock);
        try
        {
            recorder.Initialize(path, device, sessions, writers);
            return recorder;
        }
        catch
        {
            recorder.Dispose();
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
    /// <exception cref="IOException">Media Foundation cannot create the AAC track.</exception>
    internal static int AddAudioStream(ISinkWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        try
        {
            return writer.AddAudioStream(RecordingAudioTimeline.SampleRate, AudioTrack.Channels);
        }
        catch (SharpGenException exception)
        {
            throw new IOException($"Recording could not start: Media Foundation could not create the AAC audio track (48 kHz stereo): {exception.Message}", exception);
        }
    }

    /// <summary>Writes interleaved 16-bit stereo PCM to a sink writer's audio stream at its sample position.</summary>
    /// <param name="writer">The sink writer.</param>
    /// <param name="stream">The audio stream index.</param>
    /// <param name="samples">The interleaved samples; only the first <paramref name="frames"/> frames are written.</param>
    /// <param name="frames">The sample frames.</param>
    /// <param name="position">The first sample position on the recording's 48 kHz timeline.</param>
    /// <exception cref="IOException">Media Foundation rejected the samples.</exception>
    internal static void WriteAudioSamples(ISinkWriter writer, int stream, short[] samples, int frames, long position)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(samples);
        int count = checked(frames * AudioTrack.Channels);
        long time = SampleTime(position, RecordingAudioTimeline.SampleRate);
        long duration = SampleTime(position + frames, RecordingAudioTimeline.SampleRate) - time;
        try
        {
            writer.WriteAudio(stream, samples.AsSpan(0, count), time, duration);
        }
        catch (SharpGenException exception)
        {
            throw new IOException("Media Foundation rejected recorded audio: " + exception.Message, exception);
        }
    }

    /// <summary>Gets a timeline position's media time in 100 ns units, rounded down; a sample lasts until the next one's time.</summary>
    /// <param name="position">The position on the timeline.</param>
    /// <param name="rate">The timeline's positions per second.</param>
    /// <returns>The media time.</returns>
    internal static long SampleTime(long position, int rate) => checked(position * TicksPerSecond / rate);

    /// <summary>Converts the latest composition and fills earlier missed slots with the previous GPU image.</summary>
    /// <param name="presentation">The completed composition texture.</param>
    /// <param name="frameIndex">The elapsed 60 Hz recording slot.</param>
    internal void AppendVideo(IGpuTexture presentation, long frameIndex)
    {
        RequireThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished || frameIndex < _nextFrame)
        {
            throw new InvalidOperationException("Video recording received a non-monotonic frame or was already finalized.");
        }

        // While no browser stream is active the video's time is known silence; the track keeps pace with the video.
        if (!_audioTimeline.IsStreamActive)
        {
            _audio!.AdvanceSilenceTo(RecordingAudioTimeline.FrameSamplePosition(frameIndex, FramesPerSecond));
        }

        _audio!.Drain();

        if (_previous is not null)
        {
            while (_nextFrame < frameIndex)
            {
                WriteSample(_previous);
            }
        }

        // Reserve capacity before allocating a GPU texture, so delayed native
        // consumers cannot create an unbounded collection of conversion surfaces.
        AcquireSlot();
        IGpuTexture? converted = null;
        try
        {
            converted = _converter!.Convert(presentation);
        }
        catch
        {
            _slots.Release();
            throw;
        }

        _previous?.Dispose();
        _previous = converted;
        WriteSample(converted, slotReserved: true);
    }

    /// <summary>Drains the hardware encoder and finalizes the MP4 container.</summary>
    internal void Finish()
    {
        RequireThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
        {
            return;
        }

        if (_nextFrame == 0)
        {
            throw new IOException("The hardware encoder accepted no video frames.");
        }

        _audio!.AdvanceSilenceTo(RecordingAudioTimeline.FrameSamplePosition(_nextFrame, FramesPerSecond));
        _audio.Finish();
        _writer!.EndSegment(_videoStream);
        _writer.FinalizeFile();
        _finished = true;
    }

    private void Initialize(string path, IGpuDevice device, Func<IDisposable> sessions, Func<string, IGpuDevice, SemaphoreSlim, ISinkWriter> writers)
    {
        _session = sessions();
        if (!device.IsMultithreadProtected)
        {
            throw new InvalidOperationException("Media Foundation requires the shared D3D11 device to be multithread protected.");
        }

        _converter = WindowsVideoConverter.Create(device, _width, _height, _clock);
        _writer = writers(path, device, _slots);
        _videoStream = _writer.AddVideoStream(_width, _height, FramesPerSecond);
        _audioStream = AddAudioStream(_writer);
        _audio = AudioTrack.Create(WindowsAudioInput.Create(WriteAudio, EndAudio), _clock);
        _writer.BeginWriting();
        RequireHardwareEncoder();
        OriginTimestamp = _clock.GetTimestamp();
    }

    private void WriteAudio(short[] samples, int frames, long position) => WriteAudioSamples(_writer!, _audioStream, samples, frames, position);

    private void EndAudio() => _writer!.EndSegment(_audioStream);

    private void RequireHardwareEncoder()
    {
        EncoderSelection selection = _writer!.DescribeEncoder(_videoStream);
        if (!selection.IsVideoEncoder)
        {
            throw new PlatformNotSupportedException("Media Foundation did not select the requested video encoder.");
        }

        HardwareEncoder = selection.HardwareLink;
        if (string.IsNullOrEmpty(HardwareEncoder))
        {
            throw new PlatformNotSupportedException("Media Foundation selected a software H.264 encoder.");
        }
    }

    private void WriteSample(IGpuTexture texture, bool slotReserved = false)
    {
        long time = SampleTime(_nextFrame, FramesPerSecond);
        long duration = SampleTime(_nextFrame + 1, FramesPerSecond) - time;
        if (!slotReserved)
        {
            AcquireSlot();
        }

        // The writer returns the slot exactly once: when the encoder releases the sample, or at once if it was not tracked.
        _writer!.WriteVideo(_videoStream, texture, time, duration);
        _nextFrame++;
    }

    private void AcquireSlot()
    {
        if (_slots.Wait(0))
        {
            return;
        }

        using var timeout = new CancellationTokenSource(SlotTimeout, _clock);
        try
        {
            _slots.WaitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException exception)
        {
            throw new IOException("The hardware encoder retained all eight GPU video samples for ten seconds.", exception);
        }
    }

    private void RequireThread()
    {
        if (_thread != Thread.CurrentThread)
        {
            throw new InvalidOperationException("Media Foundation recording must remain on its owning thread.");
        }
    }
}
