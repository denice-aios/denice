// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Recording;

/// <summary>
/// One OS's hardware H.264/AAC MP4 encoder as the shared <see cref="RecordingPipeline"/> drives it (AVFoundation, Media
/// Foundation, NVENC through GStreamer). Each member is one encoder step; the pipeline owns every recording decision:
/// frame order, the pending captures, backpressure drops, the copy that keeps a long-shown frame within a movie fragment,
/// the finalization timeout and the thread. Each OS registers its
/// one encoder as a shared service in its PlatformServices.Register; the run starts it (<see cref="Start"/>) for a
/// recording and the pipeline closes it (<see cref="Close"/>) when the recording is released, after which it may start
/// again. Once started, every member throws only <see cref="RecordingException"/>. Disposing it (the lookup does at
/// shutdown) closes it if it is started.
/// </summary>
internal interface IVideoEncoder : IDisposable
{
    /// <summary>Gets the encoder the OS selected, for the run's report.</summary>
    string Name { get; }

    /// <summary>Gets the AAC track's input, which the encoder owns and releases when it closes.</summary>
    IAudioTrackInput Audio { get; }

    /// <summary>
    /// Gets a value indicating whether the encoder takes another video frame now. <see langword="false"/> is backpressure,
    /// unless <see cref="ThrowIfFailed"/> then reports a failure.
    /// </summary>
    bool IsReadyForVideo { get; }

    /// <summary>
    /// Gets what the encoder's readiness depends on, for the recording's drop and drain traces: an encoder with more than
    /// one reason to be busy names each one's figures.
    /// </summary>
    string Readiness => IsReadyForVideo ? "ready" : "busy";

    /// <summary>
    /// Starts a recording of the frames the registered <see cref="Frames.IDesktopWindow"/> presents, on its GPU device.
    /// </summary>
    /// <param name="path">The MP4 destination, which must not already exist.</param>
    /// <param name="size">The encoder's even pixel size.</param>
    /// <exception cref="RecordingException">The encoder could not start.</exception>
    void Start(string path, SKSizeI size);

    /// <summary>
    /// Releases the recording's native encoder, finalized, cancelled or failed; the next recording starts it again. Closing
    /// a closed encoder does nothing.
    /// </summary>
    void Close();

    /// <summary>Throws the encoder's failure, if it has one.</summary>
    /// <exception cref="RecordingException">The encoder failed.</exception>
    void ThrowIfFailed();

    /// <summary>
    /// Copies the frame the window just drew into the encoder's next buffer, on the window's draw context, and submits the
    /// copy to the GPU without waiting; the buffer is the encoder's until <see cref="Submit"/>. Called only while
    /// <see cref="IsReadyForVideo"/>, which counts buffers still being copied.
    /// </summary>
    /// <param name="frameIndex">The frame's slot on the run's frame clock, which the window signals after the copy.</param>
    void Capture(long frameIndex);

    /// <summary>Gets whether a capture's GPU copy has finished, without waiting; captures finish in the order they were made.</summary>
    /// <param name="frameIndex">The captured frame's slot.</param>
    /// <returns><see langword="true"/> once the copy has finished.</returns>
    bool IsCaptured(long frameIndex);

    /// <summary>
    /// Hands a finished capture to the encoder at its presentation time. Times only increase and may skip slots: the
    /// previous frame stays on screen until this one (variable frame timing), which every OS's encoder keeps as given
    /// (UnevenFrameTimesProof).
    /// </summary>
    /// <param name="frameIndex">The frame's timestamp numerator: the slot it was captured at.</param>
    /// <param name="fps">The frame's timestamp denominator.</param>
    void Submit(long frameIndex, int fps);

    /// <summary>
    /// Submits the last handed-over frame again at a later slot. The recording does this only when a frame has stayed on
    /// screen as long as one MP4 movie fragment may hold it (<see cref="RecordingPipeline.LongestFrameSlots"/>), and only
    /// once no capture is pending, so the copy follows every frame before it.
    /// </summary>
    /// <param name="frameIndex">The copy's slot on the run's frame clock.</param>
    /// <param name="fps">The frame's timestamp denominator.</param>
    void SubmitHeld(long frameIndex, int fps);

    /// <summary>Ends the video stream after its last frame.</summary>
    void EndVideo();

    /// <summary>Finalizes the MP4; runs on a worker thread, never the thread that drives the recording.</summary>
    /// <returns>Whether the file finalized.</returns>
    bool FinishWriting();

    /// <summary>Abandons a recording that has no video, without finalizing it.</summary>
    void Cancel();
}
