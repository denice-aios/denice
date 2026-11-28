// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.CrossPlatform.Recording;

/// <summary>
/// Places browser audio packets on a recording's sample timeline, shared by every recorder. Packet samples define the
/// audio clock: a packet continues the previous one unless its timestamp leaves a gap larger than one packet, so silence
/// fills a gap only when the next timestamped packet establishes it. While no stream is active, video time is silence;
/// finalization extends silence to the end of the video. Not thread-safe: the owning recorder serializes every call.
/// </summary>
internal sealed class RecordingAudioTimeline
{
    /// <summary>The recording's audio sample rate.</summary>
    internal const int SampleRate = 48000;

    private readonly Func<TimeSpan> _recordingElapsed;
    private long? _origin;
    private long _startSample;
    private long _nextSample;
    private long _lastPts;

    private RecordingAudioTimeline(Func<TimeSpan> recordingElapsed) => _recordingElapsed = recordingElapsed;

    /// <summary>Gets a value indicating whether a browser audio stream is active, so video time is not known silence.</summary>
    internal bool IsStreamActive { get; private set; }

    /// <summary>Gets the sample frames placed so far.</summary>
    internal long Samples { get; private set; }

    /// <summary>Gets the silent sample frames between placed packets.</summary>
    internal long GapSamples { get; private set; }

    /// <summary>Gets the packets placed so far.</summary>
    internal long Packets { get; private set; }

    /// <summary>Creates the timeline of a recording.</summary>
    /// <param name="recordingElapsed">Reads the time since the recording's origin on the shared recording clock; read only when a stream epoch anchors.</param>
    /// <returns>The empty timeline.</returns>
    internal static RecordingAudioTimeline Create(Func<TimeSpan> recordingElapsed)
    {
        ArgumentNullException.ThrowIfNull(recordingElapsed);
        return new(recordingElapsed);
    }

    /// <summary>Gets the audio sample position of a video frame timestamp.</summary>
    /// <param name="frameIndex">The zero-based video frame timestamp.</param>
    /// <param name="fps">The video timestamp rate.</param>
    /// <returns>The first audio sample at that video time.</returns>
    internal static long FrameSamplePosition(long frameIndex, int fps) => frameIndex * SampleRate / fps;

    /// <summary>Describes one packet the encoder input refused, for the recording failure report.</summary>
    /// <param name="channels">The packet's channel count.</param>
    /// <param name="frames">The packet's sample frames.</param>
    /// <param name="sampleRate">The packet's sample rate.</param>
    /// <param name="ptsMilliseconds">The packet's browser timestamp.</param>
    /// <param name="position">The position <see cref="Place"/> returned for it.</param>
    /// <returns>The packet's figures.</returns>
    internal static string DescribePacket(int channels, int frames, int sampleRate, long ptsMilliseconds, long position) =>
        string.Create(CultureInfo.InvariantCulture, $"Audio packet: channels={channels}, frames={frames}, rate={sampleRate}, pts={ptsMilliseconds}, position={position}");

    /// <summary>Starts a new browser audio epoch: the next packet anchors to the recording clock.</summary>
    internal void BeginStream()
    {
        _origin = null;
        IsStreamActive = true;
    }

    /// <summary>Marks the stream inactive so subsequent video time is silence.</summary>
    internal void EndStream() => IsStreamActive = false;

    /// <summary>Places one packet on the timeline and counts it; <see cref="Advance"/> follows once the encoder accepts it.</summary>
    /// <param name="ptsMilliseconds">The packet's presentation time in host-clock milliseconds.</param>
    /// <param name="frames">The packet's sample frames.</param>
    /// <param name="sampleRate">The packet's sample rate.</param>
    /// <returns>The packet's first sample position; any gap before it is silence.</returns>
    internal long Place(long ptsMilliseconds, int frames, int sampleRate)
    {
        IsStreamActive = true;
        if (_origin is null)
        {
            // CEF audio_capturer.cc supplies TimeTicks milliseconds, despite the public
            // header describing Unix time. Anchor its epoch to this shared capture clock.
            Anchor(ptsMilliseconds, sampleRate);
            _nextSample = _startSample;
        }

        // Packet samples define the audio clock; millisecond source timestamps cannot describe
        // individual samples. Preserve gaps larger than one packet instead of adding rounding gaps.
        long sourcePosition = _startSample + ((ptsMilliseconds - _origin!.Value) * sampleRate / 1000);
        if (_nextSample - sourcePosition > frames)
        {
            // A backwards source-clock jump starts a new epoch without rewinding encoded samples.
            Anchor(ptsMilliseconds, sampleRate);
            sourcePosition = _startSample;
        }

        long position = sourcePosition - _nextSample > frames ? sourcePosition : _nextSample;
        if (Packets > 0)
        {
            GapSamples += position - _nextSample;
        }

        Samples += frames;
        Packets++;
        _lastPts = ptsMilliseconds;
        return position;
    }

    /// <summary>Moves the timeline past a packet the encoder accepted.</summary>
    /// <param name="position">The position <see cref="Place"/> returned.</param>
    /// <param name="frames">The packet's sample frames.</param>
    internal void Advance(long position, int frames) => _nextSample = position + frames;

    /// <summary>Describes the placed audio for an encoder failure report.</summary>
    /// <returns>The sample, gap, packet and source-duration counts.</returns>
    internal string Describe() =>
        string.Create(CultureInfo.InvariantCulture, $"Audio samples={Samples}, gaps={GapSamples}, packets={Packets}, source duration={_lastPts - _origin}ms");

    private void Anchor(long ptsMilliseconds, int sampleRate)
    {
        _origin = ptsMilliseconds;
        _startSample = Math.Max(_nextSample, _recordingElapsed().Ticks * sampleRate / TimeSpan.TicksPerSecond);
    }
}
