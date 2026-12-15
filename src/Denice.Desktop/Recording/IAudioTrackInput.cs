// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Recording;

/// <summary>The encoder input of a recording's audio track, one per recorder: the planned writes of <see cref="AudioTrack"/> land here.</summary>
public interface IAudioTrackInput
{
    /// <summary>The channels every track carries: the mixer's stereo.</summary>
    const int Channels = 2;

    /// <summary>The recording's audio sample rate.</summary>
    const int SampleRate = 48000;

    /// <summary>Gets a value indicating whether the input accepts another block now.</summary>
    bool IsReady { get; }

    /// <summary>Submits one block of interleaved stereo samples at its sample position.</summary>
    /// <param name="interleaved">The samples; at least <paramref name="frames"/> stereo frames.</param>
    /// <param name="frames">The sample frames to submit.</param>
    /// <param name="samplePosition">The first sample's position on the recording's timeline.</param>
    void Write(float[] interleaved, int frames, long samplePosition);

    /// <summary>Ends the track after its last block.</summary>
    void Complete();
}
