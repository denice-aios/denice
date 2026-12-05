// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Recording;

/// <summary>
/// One OS's hardware H.264/AAC MP4 encoder as the shared <see cref="RecordingPipeline"/> drives it (AVFoundation, Media
/// Foundation, NVENC through GStreamer). Each member is one encoder step; the pipeline owns every recording decision:
/// frame order, backpressure drops, held frames, the drains, the finalization timeout and the thread. Once created, every
/// member throws only <see cref="RecordingException"/>.
/// </summary>
internal interface IVideoEncoder : IDisposable
{
    /// <summary>Gets the encoder the OS selected, for the run's report.</summary>
    string Name { get; }

    /// <summary>Gets the AAC track's input, which the encoder owns and releases with itself.</summary>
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

    /// <summary>Throws the encoder's failure, if it has one.</summary>
    /// <exception cref="RecordingException">The encoder failed.</exception>
    void ThrowIfFailed();

    /// <summary>Copies the presented frame into the encoder, submits it at its time, and keeps it as the held frame.</summary>
    /// <param name="frameIndex">The frame's timestamp numerator.</param>
    /// <param name="fps">The frame's timestamp denominator.</param>
    void CaptureAndSubmit(long frameIndex, int fps);

    /// <summary>Submits the held frame again at a later time.</summary>
    /// <param name="frameIndex">The frame's timestamp numerator.</param>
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
