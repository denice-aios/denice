// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// The Windows hardware H.264/AAC encoder: one Media Foundation MP4 sink writer, with GPU video samples (DXGI surface
/// buffers on tracked samples) and PCM audio samples. Each member is one native step; Media Foundation failures surface as
/// its exceptions. The recorder that holds the interface owns every decision (stream order, frame timing, held frames,
/// sample capacity and its timeout, error wording), so that logic runs against a fake on any machine.
/// </summary>
internal interface ISinkWriter : IDisposable
{
    /// <summary>Adds the H.264 video stream (12 Mbit/s, progressive, BT.709) with NV12 input, before writing starts.</summary>
    /// <param name="width">The even encoded width.</param>
    /// <param name="height">The even encoded height.</param>
    /// <param name="framesPerSecond">The frame rate.</param>
    /// <returns>The video stream index.</returns>
    int AddVideoStream(uint width, uint height, int framesPerSecond);

    /// <summary>Adds the AAC audio stream (128 kbit/s) with 16-bit interleaved PCM input, before writing starts.</summary>
    /// <param name="sampleRate">The sample rate.</param>
    /// <param name="channels">The channel count.</param>
    /// <returns>The audio stream index.</returns>
    int AddAudioStream(int sampleRate, int channels);

    /// <summary>Starts writing.</summary>
    void BeginWriting();

    /// <summary>Describes the transform Media Foundation selected for a stream.</summary>
    /// <param name="stream">The stream index.</param>
    /// <returns>The selection.</returns>
    EncoderSelection DescribeEncoder(int stream);

    /// <summary>
    /// Writes one NV12 texture as a video sample. The call returns its reserved slot of the writer's capacity semaphore
    /// exactly once: through the sample's allocator when the encoder releases the sample, or at once when the sample could
    /// not be tracked.
    /// </summary>
    /// <param name="stream">The video stream index.</param>
    /// <param name="texture">The NV12 texture, read by the encoder until it releases the sample.</param>
    /// <param name="time">The sample time in 100 ns units.</param>
    /// <param name="duration">The sample duration in 100 ns units.</param>
    void WriteVideo(int stream, IGpuTexture texture, long time, long duration);

    /// <summary>Writes interleaved 16-bit PCM as an audio sample.</summary>
    /// <param name="stream">The audio stream index.</param>
    /// <param name="samples">The interleaved samples, copied during the call.</param>
    /// <param name="time">The sample time in 100 ns units.</param>
    /// <param name="duration">The sample duration in 100 ns units.</param>
    void WriteAudio(int stream, ReadOnlySpan<short> samples, long time, long duration);

    /// <summary>Marks the end of a stream's segment.</summary>
    /// <param name="stream">The stream index.</param>
    void EndSegment(int stream);

    /// <summary>Drains the encoders and finalizes the MP4 container.</summary>
    void FinalizeFile();
}
