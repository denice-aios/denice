// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SharpGen.Runtime;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// The Windows hardware H.264/AAC MP4 encoder for the shared <see cref="RecordingPipeline"/>: one Media Foundation sink
/// writer (<see cref="ISinkWriter"/>) with GPU video and 16-bit PCM audio (production-audio-core). Its own parts are only
/// what differs on Windows: a frame is captured by submitting a conversion of the presented D3D11 composition into a free
/// slot's NV12 texture of a pool of eight (<see cref="Nv12Pool"/>) on the window's draw device, without waiting, and the
/// capture has finished once the window's frame signal has passed its frame. A slot is free while no pending capture and
/// no sample Media Foundation still holds uses its texture; each slot's tracked-sample allocator callback
/// tells the encoder when Media Foundation releases a sample of it. Readiness is a free slot, with at most eight GPU
/// samples held by Media Foundation or pending at once; frame and sample times are 100 ns units; the AAC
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
    /// <summary>The NV12 slots, and the GPU video samples Media Foundation may hold or the encoder have pending at once.</summary>
    internal const int Capacity = 8;

    private const long TicksPerSecond = 10_000_000;
    private const int NoSlot = -1;
    private readonly Queue<(long Frame, int Slot)> _captures = new();
    private readonly Nv12Pool _pool = new(Capacity);
    private uint _width;
    private uint _height;
    private WindowsVideoConverter? _converter;
    private Handle? _writer;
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
    public bool IsReadyForVideo => Outstanding < Capacity && FreeSlot() != NoSlot;

    /// <inheritdoc />
    public string Readiness =>
        string.Create(CultureInfo.InvariantCulture, $"video samples held by Media Foundation {Slots.Total}, captures pending {_captures.Count}, of {Capacity}; free NV12 slot {FreeSlot() != NoSlot}");

    /// <inheritdoc />
    bool IAudioTrackInput.IsReady => true;

    /// <summary>Gets the registered window's open compositor, whose device the encoder shares and whose presentation it records.</summary>
    private static WindowsGpuContext Compositor =>
        ServiceLookup.Get<WindowsDesktopWindow>().Gpu;

    /// <summary>Gets the samples Media Foundation holds on each slot, which the writer owns.</summary>
    private VideoSampleSlots Slots => ServiceLookup.Get<ISinkWriter>().SampleSlots(_writer!);

    /// <summary>Gets the GPU video samples Media Foundation holds and the captures pending, together.</summary>
    private int Outstanding => Slots.Total + _captures.Count;

    /// <summary>
    /// Raises, once, a failure the native release keeper recorded while it waited for Media Foundation to let go of a sample
    /// callback (<see cref="NativeReleaseFailureRecorder"/>), as a <see cref="RecordingException"/>. Every Media Foundation
    /// failure itself surfaces from the call that met it; the writer keeps no failure state.
    /// </summary>
    /// <exception cref="RecordingException">The native release keeper recorded a failure since it was last raised.</exception>
    public void ThrowIfFailed()
    {
        CallbackFailures released = ServiceLookup.Get<NativeReleaseFailureRecorder>().Failures;
        try
        {
            released.ThrowIfFailed();
        }
        catch (CallbackFailedException failure)
        {
            // The keeper outlives each recording: its failure is raised once, not by every recording after it.
            released.Reset();
            throw new RecordingException(failure.Message, failure);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The conversion goes into a free slot's texture, which stays the capture's until it is handed over; a failed
    /// conversion leaves the slot free.
    /// </remarks>
    public void Capture(long frameIndex)
    {
        RequireCapacity();
        int slot = FreeSlot();
        if (slot == NoSlot)
        {
            throw new RecordingException("The hardware encoder has no free NV12 slot of eight.");
        }

        try
        {
            _converter!.Convert(Compositor.Presentation, _pool.Texture(slot));
        }
        catch (Exception exception) when (exception is IOException or SharpGenException)
        {
            throw new RecordingException(exception.Message, exception);
        }

        _captures.Enqueue((frameIndex, slot));
    }

    /// <inheritdoc />
    public bool IsCaptured(long frameIndex) => ServiceLookup.Get<IWindowFrames>().CompletedFrames > frameIndex;

    /// <inheritdoc />
    /// <remarks>The capture's slot is free again once Media Foundation releases its sample.</remarks>
    public void Submit(long frameIndex, int fps)
    {
        if (!_captures.TryPeek(out (long Frame, int Slot) capture) || capture.Frame != frameIndex)
        {
            throw new RecordingException("The frame handed to the encoder is not its oldest capture.");
        }

        _ = _captures.Dequeue();
        Write(capture.Slot, frameIndex, fps);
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
    public void Start(string path, SKSizeI size, int framesPerSecond)
    {
        if (_session is not null)
        {
            throw new InvalidOperationException("The encoder has already started.");
        }

        _width = (uint)size.Width;
        _height = (uint)size.Height;
        try
        {
            Initialize(path, Compositor.Device, framesPerSecond);
        }
        catch
        {
            Close();
            throw;
        }
    }

    /// <summary>
    /// Releases the writer, forgets the pending captures, and releases the converter and the Media
    /// Foundation session; the next <see cref="Start"/> opens them again. The NV12 pool stays for the next recording of
    /// the same size on the same device.
    /// </summary>
    public void Close()
    {
        if (_writer is not null)
        {
            ServiceLookup.Get<ISinkWriter>().Release(_writer);
            _writer = null;
        }

        _captures.Clear();
        _converter?.Dispose();
        _converter = null;

        // The session closes only on the thread that opened it; it throws on any other thread.
        IDisposable? session = _session;
        _session = null;
        session?.Dispose();
        Name = string.Empty;
    }

    /// <summary>Closes the encoder and releases its NV12 pool.</summary>
    public void Dispose()
    {
        Close();
        _pool.Dispose();
    }

    /// <inheritdoc />
    void IAudioTrackInput.Write(float[] interleaved, int frames, long samplePosition)
    {
        int count = Pcm16.Convert(interleaved, frames, ref _pcm);

        // The native write copies the samples before it returns, so the conversion buffer is reused.
        WriteAudioSamples(_writer!, _audioStream, _pcm, count / IAudioTrackInput.Channels, samplePosition);
    }

    /// <inheritdoc />
    void IAudioTrackInput.Complete() => Native(() => ServiceLookup.Get<ISinkWriter>().EndSegment(_writer!, _audioStream), "Media Foundation could not end the audio stream");

    /// <summary>
    /// Adds the recording's AAC track, 48 kHz stereo at 128 kbit/s from 16-bit PCM input, to a sink writer before it begins
    /// writing. A track that cannot be created fails the recording's start with an error naming it: there is no video-only
    /// fallback.
    /// </summary>
    /// <param name="writer">The sink writer.</param>
    /// <returns>The audio stream index.</returns>
    /// <exception cref="RecordingException">Media Foundation cannot create the AAC track.</exception>
    internal static int AddAudioStream(Handle writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        try
        {
            return ServiceLookup.Get<ISinkWriter>().AddAudioStream(writer, IAudioTrackInput.SampleRate, IAudioTrackInput.Channels);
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
    internal static void WriteAudioSamples(Handle writer, int stream, short[] samples, int frames, long position)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(samples);
        int count = checked(frames * IAudioTrackInput.Channels);
        long time = SampleTime(position, IAudioTrackInput.SampleRate);
        long duration = SampleTime(position + frames, IAudioTrackInput.SampleRate) - time;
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

    private void Initialize(string path, Handle device, int framesPerSecond)
    {
        _session = ServiceLookup.Get<MediaSessionMaker>()();
        if (!ServiceLookup.Get<IGpuDevice>().IsMultithreadProtected(device))
        {
            throw new InvalidOperationException("Media Foundation requires the shared D3D11 device to be multithread protected.");
        }

        _converter = WindowsVideoConverter.Create(device, _width, _height);
        _pool.Ensure(device, _width, _height);
        ISinkWriter writers = ServiceLookup.Get<ISinkWriter>();
        _writer = writers.Create(path, device, Capacity);
        _videoStream = writers.AddVideoStream(_writer, _width, _height, framesPerSecond);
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

    private void RequireCapacity()
    {
        if (Outstanding >= Capacity)
        {
            throw new RecordingException("The hardware encoder retains all eight GPU video samples.");
        }
    }

    /// <summary>Gets the lowest slot no pending capture or Media Foundation sample uses, or <see cref="NoSlot"/>.</summary>
    private int FreeSlot()
    {
        VideoSampleSlots slots = Slots;
        for (int slot = 0; slot < Capacity; slot++)
        {
            if (slots.Held(slot) == 0 && !_captures.Any(capture => capture.Slot == slot))
            {
                return slot;
            }
        }

        return NoSlot;
    }

    private void Write(int slot, long frameIndex, int fps)
    {
        long time = SampleTime(frameIndex, fps);
        long duration = SampleTime(frameIndex + 1, fps) - time;

        // The writer counts the sample on its slot until the encoder releases it, or not at all if it was not tracked.
        Native(() => ServiceLookup.Get<ISinkWriter>().WriteVideo(_writer!, _videoStream, slot, _pool.Texture(slot), time, duration), "Media Foundation rejected a video sample");
    }
}
