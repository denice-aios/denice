// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// The owned <see cref="IMediaReader"/> adapter: the owner of the Media Foundation source reader in the native owner table.
/// Its media types come from the platform exports' owner, <see cref="SinkWriter.CreateMediaType"/>. It holds no state; each
/// reader is the caller's <see cref="MediaReaderState"/>. It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out only as its interface.
/// </summary>
internal sealed class MediaReader : IMediaReader
{
    /// <summary>Initializes a new instance of the <see cref="MediaReader"/> class.</summary>
    internal MediaReader()
    {
    }

    /// <inheritdoc />
    public MediaReaderState Open(string path) => new(MediaFactory.MFCreateSourceReaderFromURL(path, null!));

    /// <inheritdoc />
    public DecodedAudioFormat DecodeAudioAsPcm16(MediaReaderState reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        using (IMFMediaType type = SinkWriter.CreateMediaType(MediaTypeGuids.Audio, AudioFormatGuids.Pcm))
        {
            type.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u).CheckError();
            reader.Reader.SetCurrentMediaType(SourceReaderIndex.FirstAudioStream, type);
        }

        using IMFMediaType actual = reader.Reader.GetCurrentMediaType(SourceReaderIndex.FirstAudioStream);
        return new DecodedAudioFormat((int)actual.GetUInt32(MediaTypeAttributeKeys.AudioSamplesPerSecond), (int)actual.GetUInt32(MediaTypeAttributeKeys.AudioNumChannels));
    }

    /// <inheritdoc />
    public DecodedVideoFormat DecodeVideoAsNv12(MediaReaderState reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        using (IMFMediaType type = SinkWriter.CreateMediaType(MediaTypeGuids.Video, VideoFormatGuids.NV12))
        {
            reader.Reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
        }

        using IMFMediaType actual = reader.Reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
        ulong size = actual.GetUInt64(MediaTypeAttributeKeys.FrameSize);
        return new DecodedVideoFormat((uint)(size >> 32), (uint)size);
    }

    /// <inheritdoc />
    public DecodedSample ReadAudio(MediaReaderState reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        using IMFSample? sample = reader.Reader.ReadSample(SourceReaderIndex.FirstAudioStream, SourceReaderControlFlag.None, out _, out SourceReaderFlag flags, out long time);
        byte[]? data = null;
        if (sample is not null)
        {
            using IMFMediaBuffer buffer = sample.ConvertToContiguousBuffer();
            buffer.Lock(out nint bytes, out _, out int length);
            try
            {
                data = new byte[length];
                Marshal.Copy(bytes, data, 0, length);
            }
            finally
            {
                buffer.Unlock();
            }
        }

        return new DecodedSample(time, data, flags.HasFlag(SourceReaderFlag.EndOfStream));
    }

    /// <inheritdoc />
    public DecodedSample ReadVideo(MediaReaderState reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        using IMFSample? sample = reader.Reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out SourceReaderFlag flags, out long time);
        byte[]? data = null;
        if (sample is not null)
        {
            using IMFMediaBuffer buffer = sample.GetBufferByIndex(0);
            using var layout = buffer.QueryInterface<IMF2DBuffer>();
            data = new byte[layout.ContiguousLength];
            layout.ContiguousCopyTo(data, data.Length);
        }

        return new DecodedSample(time, data, flags.HasFlag(SourceReaderFlag.EndOfStream));
    }

    /// <inheritdoc />
    public void Release(MediaReaderState reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        reader.Reader.Dispose();
    }
}
