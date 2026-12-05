// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;

namespace Denice.Desktop.Recording;

/// <summary>
/// Places browser audio packets on a recording's sample timeline, shared by every recorder. Packet samples define the
/// audio clock: a packet continues the previous one unless its timestamp leaves a gap larger than one packet, so silence
/// fills a gap only when the next timestamped packet establishes it. While no stream is active, video time is silence;
/// a recording fed by the browser mixer is active from the mixer's start, so video time never pre-fills silence for audio
/// the mixer has yet to deliver. Finalization extends silence to the end of the video. A packet never overlaps audio
/// already committed: its leading samples before that point are trimmed. Each stream epoch starts where its first packet was produced on
/// the recording clock, not where it was delivered, so audio queued before delivery keeps its time. On every OS the packet
/// timestamps and the recording clock share one monotonic base: the browser mixer stamps each cycle from the injected clock
/// (Linux, Windows) or from Core Audio host time (macOS, mach_absolute_time, the base of the .NET timestamp there). Not
/// thread-safe: the owning recorder serializes every call.
/// </summary>
internal sealed class RecordingAudioTimeline
{
    /// <summary>The recording's audio sample rate.</summary>
    internal const int SampleRate = 48000;

    private readonly TimeProvider _clock;
    private readonly Func<long> _recordingOrigin;
    private long? _origin;
    private long _startSample;
    private long _nextSample;
    private long _lastPts;

    private RecordingAudioTimeline(TimeProvider clock, Func<long> recordingOrigin)
    {
        _clock = clock;
        _recordingOrigin = recordingOrigin;
    }

    /// <summary>Gets a value indicating whether a browser audio stream is active, so video time is not known silence.</summary>
    internal bool IsStreamActive { get; private set; }

    /// <summary>Gets the sample frames placed so far.</summary>
    internal long Samples { get; private set; }

    /// <summary>Gets the leading sample frames trimmed because audio was already committed there.</summary>
    internal long TrimmedSamples { get; private set; }

    /// <summary>Gets the silent sample frames between placed packets.</summary>
    internal long GapSamples { get; private set; }

    /// <summary>Gets the packets placed so far.</summary>
    internal long Packets { get; private set; }

    /// <summary>Creates the timeline of a recording.</summary>
    /// <param name="clock">The shared recording clock, whose timestamp base the packet timestamps share.</param>
    /// <param name="recordingOrigin">Reads the recording's origin timestamp on that clock; read only when a stream epoch anchors.</param>
    /// <returns>The empty timeline.</returns>
    internal static RecordingAudioTimeline Create(TimeProvider clock, Func<long> recordingOrigin)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(recordingOrigin);
        return new(clock, recordingOrigin);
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

    /// <summary>Starts a new browser audio epoch: the next packet anchors where it was produced on the recording clock.</summary>
    internal void BeginStream()
    {
        _origin = null;
        IsStreamActive = true;
    }

    /// <summary>Marks the stream inactive so subsequent video time is silence.</summary>
    internal void EndStream() => IsStreamActive = false;

    /// <summary>Places one packet on the timeline and counts it; <see cref="Advance"/> follows once the encoder accepts it.</summary>
    /// <param name="ptsMilliseconds">The packet's presentation time in milliseconds on the recording clock's timestamp base.</param>
    /// <param name="frames">The packet's sample frames.</param>
    /// <param name="sampleRate">The packet's sample rate.</param>
    /// <param name="committedPosition">The end of the audio track's written or committed silent samples.</param>
    /// <returns>The packet's first sample position, any gap before which is silence, and its leading frames to trim.</returns>
    internal Placement Place(long ptsMilliseconds, int frames, int sampleRate, long committedPosition)
    {
        IsStreamActive = true;
        if (_origin is null)
        {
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

        // A packet placed where it was produced can start before audio the track already holds (millisecond timestamps, or
        // silence written while no stream was active); its samples there are dropped, never written over the track.
        int trimmed = (int)Math.Clamp(committedPosition - position, 0, frames);
        TrimmedSamples += trimmed;
        Samples += frames - trimmed;
        Packets++;
        _lastPts = ptsMilliseconds;
        return new(position, trimmed);
    }

    /// <summary>Moves the timeline past a packet the encoder accepted.</summary>
    /// <param name="position">The untrimmed position <see cref="Place"/> returned.</param>
    /// <param name="frames">The packet's sample frames.</param>
    internal void Advance(long position, int frames) => _nextSample = position + frames;

    /// <summary>
    /// Moves the timeline to the end of the mixer's silence: its cycles up to that timestamp were silent, so the track is
    /// silence to there, and the next packet starts there unless it was produced later. It never moves the timeline back.
    /// </summary>
    /// <param name="ptsMilliseconds">The end of the mixer's silence, on the packets' timestamp base.</param>
    /// <returns>The track's sample position the silence reaches.</returns>
    internal long SilentThrough(long ptsMilliseconds)
    {
        long position = _origin is { } origin
            ? _startSample + ((ptsMilliseconds - origin) * SampleRate / 1000)
            : (TimeSpan.FromMilliseconds(ptsMilliseconds) - OnClockBase(_recordingOrigin())).Ticks * SampleRate / TimeSpan.TicksPerSecond;
        _nextSample = Math.Max(_nextSample, position);
        return _nextSample;
    }

    /// <summary>Describes the placed audio for an encoder failure report.</summary>
    /// <returns>The sample, gap, trimmed, packet and source-duration counts.</returns>
    internal string Describe() =>
        string.Create(CultureInfo.InvariantCulture, $"Audio samples={Samples}, gaps={GapSamples}, trimmed={TrimmedSamples}, packets={Packets}, source duration={_lastPts - _origin}ms");

    private void Anchor(long ptsMilliseconds, int sampleRate)
    {
        // The packet was produced at its timestamp, which may be well before this delivery (the mixer queues audio until the
        // main thread drains it). Its recording time is the time elapsed now less how long ago it was produced; on the shared
        // base that is its timestamp less the recording's origin, so the delivery time cancels and is not read. It never
        // rewinds placed samples, and a packet produced before the recording's origin starts at the origin, not before it.
        TimeSpan atPacket = TimeSpan.FromMilliseconds(ptsMilliseconds) - OnClockBase(_recordingOrigin());
        _origin = ptsMilliseconds;
        _startSample = Math.Max(_nextSample, atPacket.Ticks * sampleRate / TimeSpan.TicksPerSecond);
    }

    private TimeSpan OnClockBase(long timestamp) =>
        new(checked((long)((Int128)timestamp * TimeSpan.TicksPerSecond / _clock.TimestampFrequency)));

    /// <summary>Where a packet goes on the timeline.</summary>
    /// <param name="Position">The packet's first sample position before trimming; <see cref="Advance"/> takes it.</param>
    /// <param name="TrimmedFrames">The packet's leading frames already covered by committed audio, which are not written.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Placement(long Position, int TrimmedFrames);
}
