// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// The owned <see cref="IMediaReader"/> adapter: the owner of the Media Foundation source reader in the native owner table.
/// Its media types come from the platform exports' owner, <see cref="SinkWriter.CreateMediaType"/>. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class MediaReader : IMediaReader
{
    private readonly IMFSourceReader _reader;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private MediaReader(IMFSourceReader reader)
    {
        _reader = reader;
    }

    /// <inheritdoc />
    public DecodedAudioFormat DecodeAudioAsPcm16()
    {
        using (IMFMediaType type = SinkWriter.CreateMediaType(MediaTypeGuids.Audio, AudioFormatGuids.Pcm))
        {
            type.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u).CheckError();
            _reader.SetCurrentMediaType(SourceReaderIndex.FirstAudioStream, type);
        }

        using IMFMediaType actual = _reader.GetCurrentMediaType(SourceReaderIndex.FirstAudioStream);
        return new DecodedAudioFormat((int)actual.GetUInt32(MediaTypeAttributeKeys.AudioSamplesPerSecond), (int)actual.GetUInt32(MediaTypeAttributeKeys.AudioNumChannels));
    }

    /// <inheritdoc />
    public DecodedVideoFormat DecodeVideoAsNv12()
    {
        using (IMFMediaType type = SinkWriter.CreateMediaType(MediaTypeGuids.Video, VideoFormatGuids.NV12))
        {
            _reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
        }

        using IMFMediaType actual = _reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
        ulong size = actual.GetUInt64(MediaTypeAttributeKeys.FrameSize);
        return new DecodedVideoFormat((uint)(size >> 32), (uint)size);
    }

    /// <inheritdoc />
    public DecodedSample ReadAudio()
    {
        using IMFSample? sample = _reader.ReadSample(SourceReaderIndex.FirstAudioStream, SourceReaderControlFlag.None, out _, out SourceReaderFlag flags, out long time);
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
    public DecodedSample ReadVideo()
    {
        using IMFSample? sample = _reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out SourceReaderFlag flags, out long time);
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
    public void Dispose() => _reader.Dispose();

    /// <summary>Opens an MP4 for decoding; the calling thread must hold a Media Foundation session.</summary>
    /// <param name="path">The MP4 file.</param>
    /// <returns>The reader, as its interface.</returns>
    internal static IMediaReader Open(string path) => new MediaReader(MediaFactory.MFCreateSourceReaderFromURL(path, null!));
}
