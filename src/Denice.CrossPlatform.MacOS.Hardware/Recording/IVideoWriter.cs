// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

/// <summary>
/// The macOS hardware H.264 encoder: AVFoundation MP4 writers (<see cref="VideoWriterState"/>), each with its real-time
/// video input, the pixel-buffer adaptor and its pool, and the AAC input the recording's audio track feeds. Each member is
/// one native step; the recorder that keeps the writer owns every decision (frame order, backpressure,
/// timeouts, error wording), so that logic runs against a fake on any machine.
/// </summary>
internal interface IVideoWriter
{
    /// <summary>Creates an H.264 MP4 writer for a destination that must not exist yet.</summary>
    /// <param name="destination">The destination file.</param>
    /// <param name="width">The fixed video width.</param>
    /// <param name="height">The fixed video height.</param>
    /// <returns>The writer, not yet started, owned by the caller.</returns>
    /// <exception cref="IOException">The writer cannot be created or cannot accept H.264 video.</exception>
    VideoWriterState Open(string destination, int width, int height);

    /// <summary>Gets a value indicating whether the writer is still writing (AVAssetWriterStatusWriting).</summary>
    /// <param name="writer">The writer.</param>
    /// <returns>Whether it is writing.</returns>
    bool IsWriting(VideoWriterState writer);

    /// <summary>Gets a value indicating whether the video input accepts another frame now.</summary>
    /// <param name="writer">The writer.</param>
    /// <returns>Whether it is ready.</returns>
    bool IsReadyForVideo(VideoWriterState writer);

    /// <summary>Gets the writer's current error as text: the description, its domain and code, and its details.</summary>
    /// <param name="writer">The writer.</param>
    /// <returns>The error text.</returns>
    string ErrorDescription(VideoWriterState writer);

    /// <summary>Adds the real-time AAC input before writing starts.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="sampleRate">The samples per second.</param>
    /// <param name="channels">The channel count.</param>
    /// <param name="bitRate">The encoder bit rate.</param>
    /// <returns>The input, owned by the caller.</returns>
    /// <exception cref="IOException">The writer cannot accept the input.</exception>
    AudioInputState AddAudioInput(VideoWriterState writer, int sampleRate, int channels, int bitRate);

    /// <summary>
    /// Starts writing and opens the session at time zero. The MP4 is not fragmented (Tim's choice, option A: "GO"): with
    /// one-second movie fragments AVAssetWriter failed with AVFoundationErrorDomain -11800 / OSStatus -16341 after any pause
    /// longer than a quarter second between frames (probe runs 47581814797 and 47584034747), and without them pauses of up
    /// to ten seconds finalize. The index is written when the recording finalizes, as on Windows and Linux.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="fps">The video timescale.</param>
    /// <returns>Whether writing started.</returns>
    bool Start(VideoWriterState writer, int fps);

    /// <summary>Takes a buffer from the pool, which applies a fixed allocation threshold.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="buffer">The owned buffer, or <see langword="null"/> when the status is not zero.</param>
    /// <returns>The Core Video status: zero on success, <c>kCVReturnWouldExceedAllocationThreshold</c> (-6689) under backpressure.</returns>
    int TryCreatePixelBuffer(VideoWriterState writer, out PixelBufferState? buffer);

    /// <summary>Appends a buffer at a frame timestamp.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="buffer">A buffer this writer created.</param>
    /// <param name="frameIndex">The frame timestamp numerator.</param>
    /// <param name="fps">The frame timestamp denominator.</param>
    /// <returns>Whether the input accepted the frame.</returns>
    bool Append(VideoWriterState writer, PixelBufferState buffer, long frameIndex, int fps);

    /// <summary>Marks the video input finished.</summary>
    /// <param name="writer">The writer.</param>
    void FinishVideo(VideoWriterState writer);

    /// <summary>Finalizes the MP4 synchronously; must not run on the application main thread.</summary>
    /// <param name="writer">The writer.</param>
    /// <returns>Whether the file finalized.</returns>
    bool FinishWriting(VideoWriterState writer);

    /// <summary>Cancels writing and removes the partial output.</summary>
    /// <param name="writer">The writer.</param>
    void CancelWriting(VideoWriterState writer);
}
