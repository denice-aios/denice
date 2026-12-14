// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The recording's GStreamer graph: CUDA frames through a hardware H.264 encoder on the capture's own device (NVENC, a CPU
/// fallback rejected), h264parse and a queue, and interleaved float audio through audioconvert, avenc_aac and aacparse,
/// both into mp4mux and an fdsink on the new file. Every element comes from the packaged runtime. The graph keeps its
/// first failure: a refused video write, a bus error, an early end of stream, or a frame release that failed;
/// <see cref="ThrowIfFailed"/> and the later steps report it.
/// </summary>
public interface IGstRecorder
{
    /// <summary>
    /// Builds the graph on a capture context and plays it. The file is created, exclusively, only after every element
    /// exists, so a missing element fails the start before the file does.
    /// </summary>
    /// <param name="capture">The capture context (<see cref="ICudaCapture.Open"/>), which must outlive the recording.</param>
    /// <param name="path">The new file's path.</param>
    /// <param name="format">The video and audio the recording takes.</param>
    /// <param name="createFile">Creates the file exclusively and returns its descriptor; the graph keeps it open until it is stopped.</param>
    /// <returns>The playing recording.</returns>
    /// <exception cref="NotSupportedException">No packaged encoder takes RGBA CUDA memory on the device, or the elements cannot link.</exception>
    /// <exception cref="InvalidOperationException">An element is unavailable (an audio element's message names it and its plugin) or GStreamer refused a step.</exception>
    /// <exception cref="AggregateException">The start failed and so did its cleanup; resources remain retained.</exception>
    Handle Create(Handle capture, string path, GstRecordingFormat format, Func<string, SafeFileHandle> createFile);

    /// <summary>Gets the encoder factory the graph chose, such as "nvh264enc".</summary>
    /// <param name="recording">The recording.</param>
    /// <returns>The factory name.</returns>
    string EncoderName(Handle recording);

    /// <summary>Gets the video frames queued in the graph's video input.</summary>
    /// <param name="recording">The recording.</param>
    /// <returns>The count.</returns>
    ulong QueuedVideoFrames(Handle recording);

    /// <summary>Gets the audio blocks queued in the graph's audio input.</summary>
    /// <param name="recording">The recording.</param>
    /// <returns>The count.</returns>
    ulong QueuedAudioBuffers(Handle recording);

    /// <summary>
    /// Writes one device frame at its presentation time. GStreamer takes a hold on the frame that it releases when it is
    /// done; the caller's own hold is unchanged. A refused write becomes the graph's failure.
    /// </summary>
    /// <param name="recording">The recording.</param>
    /// <param name="frame">A copied frame of the recording's capture context.</param>
    /// <param name="timestamp">The presentation time in nanoseconds.</param>
    /// <param name="duration">The duration in nanoseconds.</param>
    /// <exception cref="InvalidOperationException">The video stream has ended, the write was refused, or the graph has failed.</exception>
    void WriteVideo(Handle recording, Handle frame, ulong timestamp, ulong duration);

    /// <summary>Copies one block of interleaved float samples into the graph at its presentation time.</summary>
    /// <param name="recording">The recording.</param>
    /// <param name="interleaved">The samples, whole frames only; copied before the call returns.</param>
    /// <param name="timestamp">The presentation time in nanoseconds.</param>
    /// <param name="duration">The duration in nanoseconds.</param>
    /// <returns>The GstFlowReturn: zero when the block was queued.</returns>
    /// <exception cref="IOException">GStreamer could not allocate or fill a buffer.</exception>
    int WriteAudio(Handle recording, ReadOnlySpan<float> interleaved, ulong timestamp, ulong duration);

    /// <summary>Ends the video stream, once; later calls only check for failure.</summary>
    /// <param name="recording">The recording.</param>
    /// <exception cref="InvalidOperationException">GStreamer refused, or the graph has failed.</exception>
    void EndVideo(Handle recording);

    /// <summary>Ends the audio stream.</summary>
    /// <param name="recording">The recording.</param>
    /// <returns>The GstFlowReturn: zero when the end was queued.</returns>
    int EndAudio(Handle recording);

    /// <summary>Throws the graph's kept failure, a frame release failure, or the first error or early end of stream now on its bus.</summary>
    /// <param name="recording">The recording.</param>
    /// <exception cref="InvalidOperationException">The recording failed; the inner exception says how.</exception>
    void ThrowIfFailed(Handle recording);

    /// <summary>Waits, with no native bound, for the muxer's end of stream, then stops native processing. The caller bounds the wait.</summary>
    /// <param name="recording">The recording.</param>
    /// <exception cref="InvalidOperationException">The muxer stopped without an end of stream, or the recording failed.</exception>
    void WaitForEnd(Handle recording);

    /// <summary>
    /// Stops native processing (the graph goes to NULL), releases the graph and closes the file. A failure leaves the
    /// graph, the file and the recording retained.
    /// </summary>
    /// <param name="recording">The recording.</param>
    void StopPipeline(Handle recording);

    /// <summary>Stops native processing if it still runs, then lets the recording go. Later calls do nothing.</summary>
    /// <param name="recording">The recording.</param>
    void Release(Handle recording);
}
