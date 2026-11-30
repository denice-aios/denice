// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// The owned <see cref="ISinkWriter"/> adapter: the owner of the Media Foundation platform exports in the native owner table
/// (the runtime reference, media types, buffers, samples, the byte stream and the DXGI device manager) and of the sink
/// writer itself, with the tracked-sample allocator callback. It is <c>internal</c> with a <c>private</c> constructor and
/// handed out only as its interface.
/// </summary>
internal sealed class SinkWriter : ISinkWriter
{
    private const uint VideoBitsPerSecond = 12_000_000;
    private const uint AacBytesPerSecond = 16_000;
    private readonly IMFSinkWriter _writer;
    private readonly IMFByteStream? _stream;
    private readonly IMFDXGIDeviceManager? _manager;
    private readonly SemaphoreSlim? _slots;
    private readonly SampleRelease? _release;

    // Private constructor (Wall 1): only this class's own factories construct it.
    private SinkWriter(IMFSinkWriter writer, IMFByteStream? stream, IMFDXGIDeviceManager? manager, SemaphoreSlim? slots, SampleRelease? release)
    {
        _writer = writer;
        _stream = stream;
        _manager = manager;
        _slots = slots;
        _release = release;
    }

    /// <inheritdoc />
    public SemaphoreSlim SampleSlots => _slots ?? throw new InvalidOperationException("This MP4 writer has no GPU video input.");

    /// <inheritdoc />
    public int AddVideoStream(uint width, uint height, int framesPerSecond)
    {
        using IMFMediaType output = CreateVideoType(VideoFormatGuids.H264, width, height, framesPerSecond);
        output.Set(MediaTypeAttributeKeys.AvgBitrate, VideoBitsPerSecond).CheckError();
        int stream = _writer.AddStream(output);
        using IMFMediaType input = CreateVideoType(VideoFormatGuids.NV12, width, height, framesPerSecond);
        _writer.SetInputMediaType(stream, input, null!);
        return stream;
    }

    /// <inheritdoc />
    public int AddAudioStream(int sampleRate, int channels)
    {
        using IMFMediaType output = CreateAudioType(AudioFormatGuids.Aac, sampleRate, channels);
        output.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, AacBytesPerSecond).CheckError();
        int stream = _writer.AddStream(output);
        using IMFMediaType input = CreateAudioType(AudioFormatGuids.Pcm, sampleRate, channels);
        input.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)(channels * sizeof(short))).CheckError();
        input.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(sampleRate * channels * sizeof(short))).CheckError();
        _writer.SetInputMediaType(stream, input, null!);
        return stream;
    }

    /// <inheritdoc />
    public void BeginWriting() => _writer.BeginWriting();

    /// <inheritdoc />
    public EncoderSelection DescribeEncoder(int stream)
    {
        using var writer = _writer.QueryInterface<IMFSinkWriterEx>();
        writer.GetTransformForStream(stream, 0, out Guid category, out IMFTransform transform);
        using (transform)
        using (IMFAttributes attributes = transform.Attributes)
        {
            return category == TransformCategoryGuids.VideoEncoder
                ? new EncoderSelection(true, attributes.GetString(TransformAttributeKeys.MftEnumHardwareUrlAttribute))
                : new EncoderSelection(false, string.Empty);
        }
    }

    /// <inheritdoc />
    public void WriteVideo(int stream, IGpuTexture texture, long time, long duration)
    {
        SampleRelease release = _release ?? throw new InvalidOperationException("This MP4 writer has no GPU video input.");
        bool tracked = false;
        try
        {
            MediaFactory.MFCreateTrackedSample(out IMFTrackedSample allocation).CheckError();
            using (allocation)
            using (IMFSample sample = allocation.QueryInterface<IMFSample>())
            using (IMFMediaBuffer buffer = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, GpuTexture.Native(texture), 0, false))
            using (var layout = buffer.QueryInterface<IMF2DBuffer>())
            {
                buffer.CurrentLength = layout.ContiguousLength;
                sample.AddBuffer(buffer);
                sample.SampleTime = time;
                sample.SampleDuration = duration;
                allocation.SetAllocator(release, null!);
                tracked = true;
                _writer.WriteSample(stream, sample);
            }
        }
        finally
        {
            if (!tracked)
            {
                _slots!.Release();
            }
        }
    }

    /// <inheritdoc />
    public void WriteAudio(int stream, short[] samples, int count, long time, long duration)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, samples.Length);
        int bytes = count * sizeof(short);
        using IMFMediaBuffer buffer = MediaFactory.MFCreateMemoryBuffer(bytes);
        buffer.Lock(out nint data, out _, out _);
        try
        {
            Marshal.Copy(samples, 0, data, count);
        }
        finally
        {
            buffer.Unlock();
        }

        buffer.CurrentLength = bytes;
        using IMFSample sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = duration;
        _writer.WriteSample(stream, sample);
    }

    /// <inheritdoc />
    public void EndSegment(int stream) => _writer.NotifyEndOfSegment(stream);

    /// <inheritdoc />
    public void FinalizeFile() => _writer.Finalize();

    /// <inheritdoc />
    public void Dispose()
    {
        _writer.Dispose();
        _stream?.Dispose();
        _manager?.Dispose();

        // SharpGen's native wrapper holds only a weak managed reference. The task roots the callback until native COM
        // ownership has actually ended, then disposes this writer's capacity semaphore.
        _ = _release?.DisposeWhenReleasedAsync();
    }

    /// <summary>
    /// Creates a hardware-transform MP4 writer for a new file on the compositor's device, with a capacity of
    /// <paramref name="capacity"/> GPU video samples held by the encoder at once.
    /// </summary>
    /// <param name="path">The new MP4 destination; an existing file fails the call.</param>
    /// <param name="device">The compositor's multithread-protected hardware device.</param>
    /// <param name="capacity">The video samples the encoder may hold at once.</param>
    /// <param name="clock">The cleanup scheduling clock.</param>
    /// <returns>The writer, as its interface.</returns>
    internal static ISinkWriter Create(string path, IGpuDevice device, int capacity, TimeProvider clock)
    {
        var slots = new SemaphoreSlim(capacity, capacity);
        IMFDXGIDeviceManager manager = MediaFactory.MFCreateDXGIDeviceManager();
        IMFByteStream? stream = null;
        try
        {
            manager.ResetDevice(GpuDevice.Native(device)).CheckError();
            stream = MediaFactory.MFCreateFile(FileAccessMode.MfAccessModeWrite, FileOpenMode.MfOpenModeFailIfExist, FileFlags.FlagsNone, path);

            // MF_READWRITE_DISABLE_CONVERTERS is not set: with the D3D manager and hardware transforms it makes
            // MFCreateSinkWriterFromURL fail with E_INVALIDARG (T4 run 46386779021). The GPU converter already supplies NV12,
            // and RequireHardwareEncoder rejects any transform the sink writer inserts ahead of the encoder.
            using IMFAttributes attributes = MediaFactory.MFCreateAttributes(3);
            attributes.Set(SinkWriterAttributeKeys.D3DManager, manager).CheckError();
            attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, true).CheckError();
            attributes.Set(TranscodeAttributeKeys.TranscodeContainertype, TranscodeContainerTypeGuids.Mpeg4).CheckError();
            IMFSinkWriter writer = MediaFactory.MFCreateSinkWriterFromURL(null!, stream, attributes);
            return new SinkWriter(writer, stream, manager, slots, new SampleRelease(slots, clock));
        }
        catch
        {
            stream?.Dispose();
            manager.Dispose();
            slots.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Acquires a Media Foundation runtime reference (<c>MFStartup</c>). The per-OS assembly's session balances it with the
    /// calling thread's COM apartment reference and keeps both on that thread.
    /// </summary>
    internal static void StartRuntime() => MediaFactory.MFStartup().CheckError();

    /// <summary>Releases a Media Foundation runtime reference (<c>MFShutdown</c>).</summary>
    internal static void StopRuntime() => MediaFactory.MFShutdown().CheckError();

    /// <summary>Creates a media type with its major type and subtype set; the caller owns it and sets the rest.</summary>
    /// <param name="majorType">The major type.</param>
    /// <param name="subtype">The subtype.</param>
    /// <returns>The media type.</returns>
    internal static IMFMediaType CreateMediaType(Guid majorType, Guid subtype)
    {
        IMFMediaType type = MediaFactory.MFCreateMediaType();
        try
        {
            type.Set(MediaTypeAttributeKeys.MajorType, majorType).CheckError();
            type.Set(MediaTypeAttributeKeys.Subtype, subtype).CheckError();
            return type;
        }
        catch
        {
            type.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates an MP4 writer with no GPU video input, for a recording's audio alone: the AAC track creation and sample
    /// writes are the ones the recorder uses, on machines without a graphics adapter.
    /// </summary>
    /// <param name="path">The MP4 destination.</param>
    /// <returns>The writer, as its interface.</returns>
    internal static ISinkWriter CreateForAudio(string path) =>
        new SinkWriter(MediaFactory.MFCreateSinkWriterFromURL(path, null!, null!), null, null, null, null);

    private static IMFMediaType CreateVideoType(Guid subtype, uint width, uint height, int framesPerSecond)
    {
        IMFMediaType type = CreateMediaType(MediaTypeGuids.Video, subtype);
        try
        {
            type.Set(MediaTypeAttributeKeys.FrameSize, MediaFactory.PackSize(width, height)).CheckError();
            type.Set(MediaTypeAttributeKeys.FrameRate, MediaFactory.PackRatio(framesPerSecond, 1)).CheckError();
            type.Set(MediaTypeAttributeKeys.PixelAspectRatio, MediaFactory.PackRatio(1, 1)).CheckError();
            type.Set(MediaTypeAttributeKeys.InterlaceMode, 2u).CheckError();
            type.Set(MediaTypeAttributeKeys.VideoPrimaries, 2u).CheckError();
            type.Set(MediaTypeAttributeKeys.TransferFunction, 5u).CheckError();
            type.Set(MediaTypeAttributeKeys.YuvMatrix, 1u).CheckError();
            type.Set(MediaTypeAttributeKeys.VideoNominalRange, 1u).CheckError();
            return type;
        }
        catch
        {
            type.Dispose();
            throw;
        }
    }

    private static IMFMediaType CreateAudioType(Guid subtype, int sampleRate, int channels)
    {
        IMFMediaType type = CreateMediaType(MediaTypeGuids.Audio, subtype);
        try
        {
            type.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)sampleRate).CheckError();
            type.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)channels).CheckError();
            type.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u).CheckError();
            return type;
        }
        catch
        {
            type.Dispose();
            throw;
        }
    }
}
