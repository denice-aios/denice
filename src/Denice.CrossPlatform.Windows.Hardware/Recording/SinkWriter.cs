// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// The owned <see cref="ISinkWriter"/> adapter: the owner of the Media Foundation platform exports in the native owner table
/// (the runtime reference, media types, buffers, samples, the byte stream and the DXGI device manager) and of the sink
/// writer itself, with the tracked-sample allocator callback. It holds no state; each writer is the caller's
/// <see cref="SinkWriterState"/>. It is made only in this assembly's <see cref="Registration.Register"/> and handed out only
/// as its interface.
/// </summary>
internal sealed class SinkWriter : ISinkWriter
{
    private const uint VideoBitsPerSecond = 12_000_000;
    private const uint AacBytesPerSecond = 16_000;

    /// <summary>Initializes a new instance of the <see cref="SinkWriter"/> class.</summary>
    internal SinkWriter()
    {
    }

    /// <inheritdoc />
    public SinkWriterState Create(string path, GpuDeviceState device, int capacity)
    {
        ArgumentNullException.ThrowIfNull(device);
        var slots = new VideoSampleSlots(capacity);
        IMFDXGIDeviceManager manager = MediaFactory.MFCreateDXGIDeviceManager();
        IMFByteStream? stream = null;
        try
        {
            manager.ResetDevice(device.Device).CheckError();
            stream = MediaFactory.MFCreateFile(FileAccessMode.MfAccessModeWrite, FileOpenMode.MfOpenModeFailIfExist, FileFlags.FlagsNone, path);

            // MF_READWRITE_DISABLE_CONVERTERS is not set: with the D3D manager and hardware transforms it makes
            // MFCreateSinkWriterFromURL fail with E_INVALIDARG (T4 run 46386779021). The GPU converter already supplies NV12,
            // and RequireHardwareEncoder rejects any transform the sink writer inserts ahead of the encoder.
            using IMFAttributes attributes = MediaFactory.MFCreateAttributes(3);
            attributes.Set(SinkWriterAttributeKeys.D3DManager, manager).CheckError();
            attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, true).CheckError();
            attributes.Set(TranscodeAttributeKeys.TranscodeContainertype, TranscodeContainerTypeGuids.Mpeg4).CheckError();
            IMFSinkWriter writer = MediaFactory.MFCreateSinkWriterFromURL(null!, stream, attributes);
            return new SinkWriterState(writer, stream, manager, slots, [.. Enumerable.Range(0, capacity).Select(slot => new SampleRelease(slots, slot))]);
        }
        catch
        {
            stream?.Dispose();
            manager.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public SinkWriterState CreateForAudio(string path) =>
        new(MediaFactory.MFCreateSinkWriterFromURL(path, null!, null!), null, null, null, null);

    /// <inheritdoc />
    public VideoSampleSlots SampleSlots(SinkWriterState writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.Slots ?? throw new InvalidOperationException("This MP4 writer has no GPU video input.");
    }

    /// <inheritdoc />
    public int AddVideoStream(SinkWriterState writer, uint width, uint height, int framesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(writer);
        using IMFMediaType output = CreateVideoType(VideoFormatGuids.H264, width, height, framesPerSecond);
        output.Set(MediaTypeAttributeKeys.AvgBitrate, VideoBitsPerSecond).CheckError();
        int stream = writer.Writer.AddStream(output);
        using IMFMediaType input = CreateVideoType(VideoFormatGuids.NV12, width, height, framesPerSecond);
        writer.Writer.SetInputMediaType(stream, input, null!);
        return stream;
    }

    /// <inheritdoc />
    public int AddAudioStream(SinkWriterState writer, int sampleRate, int channels)
    {
        ArgumentNullException.ThrowIfNull(writer);
        using IMFMediaType output = CreateAudioType(AudioFormatGuids.Aac, sampleRate, channels);
        output.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, AacBytesPerSecond).CheckError();
        int stream = writer.Writer.AddStream(output);
        using IMFMediaType input = CreateAudioType(AudioFormatGuids.Pcm, sampleRate, channels);
        input.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)(channels * sizeof(short))).CheckError();
        input.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(sampleRate * channels * sizeof(short))).CheckError();
        writer.Writer.SetInputMediaType(stream, input, null!);
        return stream;
    }

    /// <inheritdoc />
    public void BeginWriting(SinkWriterState writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Writer.BeginWriting();
    }

    /// <inheritdoc />
    public EncoderSelection DescribeEncoder(SinkWriterState writer, int stream)
    {
        ArgumentNullException.ThrowIfNull(writer);
        using var extended = writer.Writer.QueryInterface<IMFSinkWriterEx>();
        extended.GetTransformForStream(stream, 0, out Guid category, out IMFTransform transform);
        using (transform)
        using (IMFAttributes attributes = transform.Attributes)
        {
            return category == TransformCategoryGuids.VideoEncoder
                ? new EncoderSelection(true, attributes.GetString(TransformAttributeKeys.MftEnumHardwareUrlAttribute))
                : new EncoderSelection(false, string.Empty);
        }
    }

    /// <inheritdoc />
    public void WriteVideo(SinkWriterState writer, int stream, int slot, GpuTextureState texture, long time, long duration)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(texture);
        SampleRelease release = (writer.Releases ?? throw new InvalidOperationException("This MP4 writer has no GPU video input."))[slot];
        VideoSampleSlots slots = writer.Slots!;
        slots.Written(slot);
        bool tracked = false;
        try
        {
            MediaFactory.MFCreateTrackedSample(out IMFTrackedSample allocation).CheckError();
            using (allocation)
            using (IMFSample sample = allocation.QueryInterface<IMFSample>())
            using (IMFMediaBuffer buffer = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, texture.Texture, 0, false))
            using (var layout = buffer.QueryInterface<IMF2DBuffer>())
            {
                buffer.CurrentLength = layout.ContiguousLength;
                sample.AddBuffer(buffer);
                sample.SampleTime = time;
                sample.SampleDuration = duration;
                allocation.SetAllocator(release, null!);
                tracked = true;
                writer.Writer.WriteSample(stream, sample);
            }
        }
        finally
        {
            if (!tracked)
            {
                _ = slots.Released(slot);
            }
        }
    }

    /// <inheritdoc />
    public void WriteAudio(SinkWriterState writer, int stream, short[] samples, int count, long time, long duration)
    {
        ArgumentNullException.ThrowIfNull(writer);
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
        writer.Writer.WriteSample(stream, sample);
    }

    /// <inheritdoc />
    public void EndSegment(SinkWriterState writer, int stream)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Writer.NotifyEndOfSegment(stream);
    }

    /// <inheritdoc />
    public void FinalizeFile(SinkWriterState writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Writer.Finalize();
    }

    /// <inheritdoc />
    public void Release(SinkWriterState writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Writer.Dispose();
        writer.Stream?.Dispose();
        writer.Manager?.Dispose();

        // SharpGen's native wrapper holds only a weak managed reference. Each task roots its slot's callback until native
        // COM ownership has actually ended, then disposes it.
        foreach (SampleRelease release in writer.Releases ?? [])
        {
            _ = release.DisposeWhenReleasedAsync();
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
