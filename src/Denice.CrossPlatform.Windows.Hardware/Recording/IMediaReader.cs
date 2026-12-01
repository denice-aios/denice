// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// Media Foundation's decoder for an MP4 the recorder wrote: the first audio stream as 16-bit PCM and the first video
/// stream as NV12, read one sample at a time. Each member is one native step; whoever holds the interface decides how many
/// samples to read and what they must contain, so a recording is verified through the same owner as its encoder.
/// </summary>
internal interface IMediaReader : IDisposable
{
    /// <summary>Selects 16-bit PCM output for the first audio stream.</summary>
    /// <returns>The decoded format the reader settled on.</returns>
    DecodedAudioFormat DecodeAudioAsPcm16();

    /// <summary>Selects NV12 output for the first video stream.</summary>
    /// <returns>The decoded frame size the reader settled on.</returns>
    DecodedVideoFormat DecodeVideoAsNv12();

    /// <summary>Reads the next decoded audio sample: its interleaved 16-bit PCM bytes.</summary>
    /// <returns>The sample, which may carry no data, and whether the stream ended.</returns>
    DecodedSample ReadAudio();

    /// <summary>Reads the next decoded video sample: its contiguous NV12 planes.</summary>
    /// <returns>The sample, which may carry no data, and whether the stream ended.</returns>
    DecodedSample ReadVideo();
}
