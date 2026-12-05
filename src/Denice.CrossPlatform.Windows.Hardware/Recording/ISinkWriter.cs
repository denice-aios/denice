// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// The Windows hardware H.264/AAC encoder: one Media Foundation MP4 sink writer, with GPU video samples (DXGI surface
/// buffers on tracked samples) and PCM audio samples. Each member is one native step; Media Foundation failures surface as
/// its exceptions. The recorder that holds the writer owns every decision (stream order, frame timing, held frames,
/// sample capacity and its timeout, error wording), so that logic runs against a fake on any machine. It is the behaviour
/// half of a writer: the writer is a <see cref="SinkWriterState"/> its owner holds.
/// </summary>
internal interface ISinkWriter
{
    /// <summary>
    /// Creates a hardware-transform MP4 writer for a new file on the compositor's device, with a capacity of
    /// <paramref name="capacity"/> GPU video samples held by the encoder at once.
    /// </summary>
    /// <param name="path">The new MP4 destination; an existing file fails the call.</param>
    /// <param name="device">The compositor's multithread-protected hardware device.</param>
    /// <param name="capacity">The video samples the encoder may hold at once.</param>
    /// <returns>The writer, released by <see cref="Release"/>.</returns>
    SinkWriterState Create(string path, GpuDeviceState device, int capacity);

    /// <summary>
    /// Creates an MP4 writer with no GPU video input, for a recording's audio alone: the AAC track creation and sample
    /// writes are the ones the recorder uses, on machines without a graphics adapter.
    /// </summary>
    /// <param name="path">The MP4 destination.</param>
    /// <returns>The writer, released by <see cref="Release"/>.</returns>
    SinkWriterState CreateForAudio(string path);

    /// <summary>
    /// Gets the capacity of GPU video samples the encoder may hold at once: one slot is reserved for each video sample
    /// before it is written and returned when the encoder releases it. The writer owns the semaphore and disposes it once
    /// native ownership of every sample has ended; the holder only waits on and releases it.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <returns>The capacity.</returns>
    SemaphoreSlim SampleSlots(SinkWriterState writer);

    /// <summary>Adds the H.264 video stream (12 Mbit/s, progressive, BT.709) with NV12 input, before writing starts.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="width">The even encoded width.</param>
    /// <param name="height">The even encoded height.</param>
    /// <param name="framesPerSecond">The frame rate.</param>
    /// <returns>The video stream index.</returns>
    int AddVideoStream(SinkWriterState writer, uint width, uint height, int framesPerSecond);

    /// <summary>Adds the AAC audio stream (128 kbit/s) with 16-bit interleaved PCM input, before writing starts.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="sampleRate">The sample rate.</param>
    /// <param name="channels">The channel count.</param>
    /// <returns>The audio stream index.</returns>
    int AddAudioStream(SinkWriterState writer, int sampleRate, int channels);

    /// <summary>Starts writing.</summary>
    /// <param name="writer">The writer.</param>
    void BeginWriting(SinkWriterState writer);

    /// <summary>Describes the transform Media Foundation selected for a stream.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="stream">The stream index.</param>
    /// <returns>The selection.</returns>
    EncoderSelection DescribeEncoder(SinkWriterState writer, int stream);

    /// <summary>
    /// Writes one NV12 texture as a video sample, for which the caller has reserved a slot of <see cref="SampleSlots"/>.
    /// The call returns that slot exactly once: through the sample's allocator when the encoder releases the sample, or at
    /// once when the sample could not be tracked.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="stream">The video stream index.</param>
    /// <param name="texture">The NV12 texture, read by the encoder until it releases the sample.</param>
    /// <param name="time">The sample time in 100 ns units.</param>
    /// <param name="duration">The sample duration in 100 ns units.</param>
    void WriteVideo(SinkWriterState writer, int stream, GpuTextureState texture, long time, long duration);

    /// <summary>Writes interleaved 16-bit PCM as an audio sample.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="stream">The audio stream index.</param>
    /// <param name="samples">The interleaved samples, copied during the call.</param>
    /// <param name="count">The number of leading samples written.</param>
    /// <param name="time">The sample time in 100 ns units.</param>
    /// <param name="duration">The sample duration in 100 ns units.</param>
    void WriteAudio(SinkWriterState writer, int stream, short[] samples, int count, long time, long duration);

    /// <summary>Marks the end of a stream's segment.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="stream">The stream index.</param>
    void EndSegment(SinkWriterState writer, int stream);

    /// <summary>Drains the encoders and finalizes the MP4 container.</summary>
    /// <param name="writer">The writer.</param>
    void FinalizeFile(SinkWriterState writer);

    /// <summary>
    /// Releases the writer, its byte stream and device manager; its sample capacity is disposed once native ownership of
    /// every sample has ended.
    /// </summary>
    /// <param name="writer">The writer.</param>
    void Release(SinkWriterState writer);
}
