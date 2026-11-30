// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// The macOS hardware H.264 encoder: one AVFoundation MP4 writer with its real-time video input, the pixel-buffer adaptor
/// and its pool, and the AAC input the recording's audio track feeds. Each member is one native step; the recorder that holds the interface owns every decision (frame order,
/// backpressure, held frames, timeouts, error wording), so that logic runs against a fake on any machine.
/// </summary>
internal interface IVideoWriter : IDisposable
{
    /// <summary>Gets a value indicating whether the writer is still writing (AVAssetWriterStatusWriting).</summary>
    bool IsWriting { get; }

    /// <summary>Gets a value indicating whether the video input accepts another frame now.</summary>
    bool IsReadyForVideo { get; }

    /// <summary>Gets the writer's current error as text: the description, its domain and code, and its details.</summary>
    string ErrorDescription { get; }

    /// <summary>Adds the real-time AAC input before writing starts.</summary>
    /// <param name="sampleRate">The samples per second.</param>
    /// <param name="channels">The channel count.</param>
    /// <param name="bitRate">The encoder bit rate.</param>
    /// <returns>The input, owned by the caller.</returns>
    /// <exception cref="IOException">The writer cannot accept the input.</exception>
    IAudioInput AddAudioInput(int sampleRate, int channels, int bitRate);

    /// <summary>Starts writing with one-second movie fragments and opens the session at time zero.</summary>
    /// <param name="fps">The video timescale.</param>
    /// <returns>Whether writing started.</returns>
    bool Start(int fps);

    /// <summary>Takes a buffer from the pool, which applies a fixed allocation threshold.</summary>
    /// <param name="buffer">The owned buffer, or <see langword="null"/> when the status is not zero.</param>
    /// <returns>The Core Video status: zero on success, <c>kCVReturnWouldExceedAllocationThreshold</c> (-6689) under backpressure.</returns>
    int TryCreatePixelBuffer(out IPixelBuffer? buffer);

    /// <summary>Appends a buffer at a frame timestamp.</summary>
    /// <param name="buffer">A buffer this writer created.</param>
    /// <param name="frameIndex">The frame timestamp numerator.</param>
    /// <param name="fps">The frame timestamp denominator.</param>
    /// <returns>Whether the input accepted the frame.</returns>
    bool Append(IPixelBuffer buffer, long frameIndex, int fps);

    /// <summary>Marks the video input finished.</summary>
    void FinishVideo();

    /// <summary>Finalizes the MP4 synchronously; must not run on the application main thread.</summary>
    /// <returns>Whether the file finalized.</returns>
    bool FinishWriting();

    /// <summary>Cancels writing and removes the partial output.</summary>
    void CancelWriting();
}
