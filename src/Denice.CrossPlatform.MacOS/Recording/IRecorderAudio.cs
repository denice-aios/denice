// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Recording;

/// <summary>The recorder side of browser audio: the desktop forwards the mixer's drained audio to the active recorder.</summary>
internal interface IRecorderAudio
{
    /// <summary>Starts the audio track; silence fills the gaps until packets arrive.</summary>
    void BeginAudioStream();

    /// <summary>Appends planar float audio at its host-clock presentation time.</summary>
    /// <param name="planarFloatPointers">One pointer per channel.</param>
    /// <param name="channels">The channel count.</param>
    /// <param name="frames">The frame count.</param>
    /// <param name="sampleRate">The sample rate (48 kHz from the mixer).</param>
    /// <param name="ptsMilliseconds">The presentation time in milliseconds on the host clock.</param>
    void AppendAudio(nint planarFloatPointers, int channels, int frames, int sampleRate, long ptsMilliseconds);

    /// <summary>Ends the audio track before the recording is finished.</summary>
    void EndAudioStream();
}
