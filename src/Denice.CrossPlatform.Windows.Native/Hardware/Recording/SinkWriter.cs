// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// The owned <see cref="ISinkWriter"/> adapter: the owner of the Media Foundation platform exports in the native owner table
/// (the runtime reference, media types, buffers, samples, the byte stream and the DXGI device manager) and of the sink
/// writer itself, with the tracked-sample allocator callback. It holds no state; each writer is the caller's
/// <see cref="SinkWriterState"/> (a <see cref="Mp4Writer"/> handle). It is made only in this assembly's <see cref="Registration.Register"/> and handed out only
/// as its interface.
/// </summary>
public sealed class SinkWriter : ISinkWriter
{
    private const uint VideoBitsPerSecond = 12_000_000;
    private const uint AacBytesPerSecond = 16_000;

    /// <summary>Initializes a new instance of the <see cref="SinkWriter"/> class.</summary>
    internal SinkWriter()
    {
    }

    /// <summary>
    /// Acquires a Media Foundation runtime reference (<c>MFStartup</c>). The per-OS assembly's session balances it with the
    /// calling thread's COM apartment reference and keeps both on that thread.
    /// </summary>
    public static void StartRuntime() => MediaFactory.MFStartup().CheckError();

    /// <summary>Releases a Media Foundation runtime reference (<c>MFShutdown</c>).</summary>
    public static void StopRuntime() => MediaFactory.MFShutdown().CheckError();

    /// <inheritdoc />
    public Handle Create(string path, Handle device, int capacity)
    {
        GpuDeviceState opened = OwnHandles.State<GpuDeviceState>(device);
        var slots = new VideoSampleSlots(capacity);
        IMFDXGIDeviceManager manager = MediaFactory.MFCreateDXGIDeviceManager();
        IMFByteStream? stream = null;
        try
        {
            manager.ResetDevice(opened.Device).CheckError();
            stream = MediaFactory.MFCreateFile(FileAccessMode.MfAccessModeWrite, FileOpenMode.MfOpenModeFailIfExist, FileFlags.FlagsNone, path);

            // MF_READWRITE_DISABLE_CONVERTERS is not set: with the D3D manager and hardware transforms it makes
            // MFCreateSinkWriterFromURL fail with E_INVALIDARG (T4 run 46386779021). The GPU converter already supplies NV12,
            // and RequireHardwareEncoder rejects any transform the sink writer inserts ahead of the encoder.
            using IMFAttributes attributes = MediaFactory.MFCreateAttributes(3);
            attributes.Set(SinkWriterAttributeKeys.D3DManager, manager).CheckError();
            attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, true).CheckError();
            attributes.Set(TranscodeAttributeKeys.TranscodeContainertype, TranscodeContainerTypeGuids.Mpeg4).CheckError();
            IMFSinkWriter writer = MediaFactory.MFCreateSinkWriterFromURL(null!, stream, attributes);
            return new Mp4Writer(new SinkWriterState(writer, stream, manager, slots, [.. Enumerable.Range(0, capacity).Select(slot => new SampleRelease(slots, slot))]));
        }
        catch
        {
            stream?.Dispose();
            manager.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public Handle CreateForAudio(string path) =>
        new Mp4Writer(new SinkWriterState(MediaFactory.MFCreateSinkWriterFromURL(path, null!, null!), null, null, null, null));

    /// <inheritdoc />
    public VideoSampleSlots SampleSlots(Handle writer)
    {
        SinkWriterState state = OwnHandles.State<SinkWriterState>(writer);
        return state.Slots ?? throw new InvalidOperationException("This MP4 writer has no GPU video input.");
    }

    /// <inheritdoc />
    public int AddVideoStream(Handle writer, uint width, uint height, int framesPerSecond)
    {
        SinkWriterState state = OwnHandles.State<SinkWriterState>(writer);
        using IMFMediaType output = CreateVideoType(VideoFormatGuids.H264, width, height, framesPerSecond);
        output.Set(MediaTypeAttributeKeys.AvgBitrate, VideoBitsPerSecond).CheckError();
        int stream = state.Writer.AddStream(output);
        using IMFMediaType input = CreateVideoType(VideoFormatGuids.NV12, width, height, framesPerSecond);
        state.Writer.SetInputMediaType(stream, input, null!);
        return stream;
    }

    /// <inheritdoc />
    public int AddAudioStream(Handle writer, int sampleRate, int channels)
    {
        SinkWriterState state = OwnHandles.State<SinkWriterState>(writer);
        using IMFMediaType output = CreateAudioType(AudioFormatGuids.Aac, sampleRate, channels);
        output.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, AacBytesPerSecond).CheckError();
        int stream = state.Writer.AddStream(output);
        using IMFMediaType input = CreateAudioType(AudioFormatGuids.Pcm, sampleRate, channels);
        input.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)(channels * sizeof(short))).CheckError();
        input.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(sampleRate * channels * sizeof(short))).CheckError();
        state.Writer.SetInputMediaType(stream, input, null!);
        return stream;
    }

    /// <inheritdoc />
    public void BeginWriting(Handle writer)
    {
        SinkWriterState state = OwnHandles.State<SinkWriterState>(writer);
        state.Writer.BeginWriting();
    }

    /// <inheritdoc />
    public EncoderSelection DescribeEncoder(Handle writer, int stream)
    {
        SinkWriterState state = OwnHandles.State<SinkWriterState>(writer);
        using var extended = state.Writer.QueryInterface<IMFSinkWriterEx>();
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
    public void WriteVideo(Handle writer, int stream, int slot, Handle texture, long time, long duration)
    {
        SinkWriterState state = OwnHandles.State<SinkWriterState>(writer);
        ID3D11Texture2D written = OwnHandles.State<GpuTextureState>(texture).Texture;
        SampleRelease release = (state.Releases ?? throw new InvalidOperationException("This MP4 writer has no GPU video input."))[slot];
        VideoSampleSlots slots = state.Slots!;
        slots.Written(slot);
        bool tracked = false;
        try
        {
            MediaFactory.MFCreateTrackedSample(out IMFTrackedSample allocation).CheckError();
            using (allocation)
            using (IMFSample sample = allocation.QueryInterface<IMFSample>())
            using (IMFMediaBuffer buffer = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, written, 0, false))
            using (var layout = buffer.QueryInterface<IMF2DBuffer>())
            {
                buffer.CurrentLength = layout.ContiguousLength;
                sample.AddBuffer(buffer);
                sample.SampleTime = time;
                sample.SampleDuration = duration;
                allocation.SetAllocator(release, null!);
                tracked = true;
                state.Writer.WriteSample(stream, sample);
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
    public void WriteAudio(Handle writer, int stream, short[] samples, int count, long time, long duration)
    {
        SinkWriterState state = OwnHandles.State<SinkWriterState>(writer);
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
        state.Writer.WriteSample(stream, sample);
    }

    /// <inheritdoc />
    public void EndSegment(Handle writer, int stream)
    {
        SinkWriterState state = OwnHandles.State<SinkWriterState>(writer);
        state.Writer.NotifyEndOfSegment(stream);
    }

    /// <inheritdoc />
    public void FinalizeFile(Handle writer)
    {
        SinkWriterState state = OwnHandles.State<SinkWriterState>(writer);
        state.Writer.Finalize();
    }

    /// <inheritdoc />
    public void Release(Handle writer)
    {
        SinkWriterState state = OwnHandles.State<SinkWriterState>(writer);
        state.Writer.Dispose();
        state.Stream?.Dispose();
        state.Manager?.Dispose();

        // SharpGen's native wrapper holds only a weak managed reference: the keeper roots each slot's callback until native
        // COM ownership has actually ended, then disposes it.
        NativeReleaseKeeper keeper = ServiceLookup.Get<NativeReleaseKeeper>();
        foreach (SampleRelease release in state.Releases ?? [])
        {
            keeper.Keep(release);
        }
    }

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
