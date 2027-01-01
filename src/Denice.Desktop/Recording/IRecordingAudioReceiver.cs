// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Recording;

/// <summary>
/// Takes the browser's audio on the recording's thread, in the order it came, from <see cref="RecordingAudioHandOff"/>.
/// </summary>
internal interface IRecordingAudioReceiver
{
    /// <summary>The stream started, with its format.</summary>
    /// <param name="channels">The channel count.</param>
    /// <param name="sampleRate">Samples per second.</param>
    void Started(int channels, int sampleRate);

    /// <summary>One packet, borrowed for this call.</summary>
    /// <param name="planarSamples">The packet's channels, one after another.</param>
    /// <param name="frames">The frames per channel.</param>
    /// <param name="pts">Its timestamp, in milliseconds.</param>
    void Packet(ReadOnlySpan<float> planarSamples, int frames, long pts);

    /// <summary>The mixer's silence ended here.</summary>
    /// <param name="pts">The end of the silence, in milliseconds.</param>
    void SilentThrough(long pts);

    /// <summary>The stream stopped.</summary>
    void Stopped();

    /// <summary>Audio was lost on the way: the run's audio failure.</summary>
    /// <param name="message">What was lost.</param>
    void Failed(string message);
}
