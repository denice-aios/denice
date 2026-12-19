// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// One playing recording that <see cref="IGstRecorder.Create"/> built: its GStreamer graph and its open file. Whoever holds
/// it owns it: disposing it stops native processing if it still runs, then lets the graph and the file go; later calls
/// do nothing.
/// </summary>
public interface IGstRecording : IDisposable
{
    /// <summary>Gets the encoder factory the graph chose, such as "nvh264enc".</summary>
    string EncoderName { get; }

    /// <summary>Gets the video frames queued in the graph's video input.</summary>
    ulong QueuedVideoFrames { get; }

    /// <summary>Gets the audio blocks queued in the graph's audio input.</summary>
    ulong QueuedAudioBuffers { get; }
}
