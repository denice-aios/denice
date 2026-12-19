// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// Media Foundation's decoder for an MP4 the recorder wrote: the first audio stream as 16-bit PCM and the first video
/// stream as NV12, read one sample at a time. Each member is one native step; whoever holds the reader decides how many
/// samples to read and what they must contain, so a recording is verified through the same owner as its encoder. It is the
/// behaviour half of a reader: the reader is a <see cref="MediaReaderState"/> its owner holds.
/// </summary>
internal interface IMediaReader
{
    /// <summary>Opens an MP4 for decoding; the calling thread must hold a Media Foundation session.</summary>
    /// <param name="path">The MP4 file.</param>
    /// <returns>The reader, released by <see cref="Release"/>.</returns>
    MediaReaderState Open(string path);

    /// <summary>Selects 16-bit PCM output for the first audio stream.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The decoded format the reader settled on.</returns>
    DecodedAudioFormat DecodeAudioAsPcm16(MediaReaderState reader);

    /// <summary>Selects NV12 output for the first video stream.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The decoded frame size the reader settled on.</returns>
    DecodedVideoFormat DecodeVideoAsNv12(MediaReaderState reader);

    /// <summary>Reads the next decoded audio sample: its interleaved 16-bit PCM bytes.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The sample, which may carry no data, and whether the stream ended.</returns>
    DecodedSample ReadAudio(MediaReaderState reader);

    /// <summary>Reads the next decoded video sample: its contiguous NV12 planes.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The sample, which may carry no data, and whether the stream ended.</returns>
    DecodedSample ReadVideo(MediaReaderState reader);

    /// <summary>Releases the source reader.</summary>
    /// <param name="reader">The reader.</param>
    void Release(MediaReaderState reader);
}
