// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Recording;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The shared recording audio timeline, driven through a fake recording clock on every OS. Packet timestamps are
/// milliseconds on that clock's timestamp base, as the browser mixer stamps them.
/// </summary>
public sealed class RecordingAudioTimelineTests
{
    private const int Rate = RecordingAudioTimeline.SampleRate;
    private const int Frames = 480;

    private readonly FakeTimeProvider _clock = new();
    private readonly long _origin;
    private int _originReads;

    public RecordingAudioTimelineTests() => _origin = _clock.GetTimestamp();

    [Fact]
    public void FrameSamplePosition_MapsVideoTimeToAudioSamples()
    {
        Assert.Equal(0, RecordingAudioTimeline.FrameSamplePosition(0, 60));
        Assert.Equal(800, RecordingAudioTimeline.FrameSamplePosition(1, 60));
        Assert.Equal(48000, RecordingAudioTimeline.FrameSamplePosition(60, 60));
        Assert.Equal(1600, RecordingAudioTimeline.FrameSamplePosition(1, 30));
    }

    [Fact]
    public void Stream_IsInactiveUntilBegunOrAPacketArrives_AndInactiveAgainAfterEnd()
    {
        RecordingAudioTimeline timeline = Create();
        Assert.False(timeline.IsStreamActive);

        timeline.BeginStream();
        Assert.True(timeline.IsStreamActive);

        timeline.EndStream();
        Assert.False(timeline.IsStreamActive);

        _ = timeline.Place(Pts(0), Frames, Rate);
        Assert.True(timeline.IsStreamActive);
    }

    [Fact]
    public void Place_AnchorsTheFirstPacketWhereItWasProduced_NotWhereItWasDelivered_ReadingTheOriginOnlyThen()
    {
        RecordingAudioTimeline timeline = Create();
        _clock.Advance(TimeSpan.FromMilliseconds(250));
        long produced = Pts(250);

        // The mixer queued the packet for 100 ms before the main thread delivered it.
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(0, _originReads);
        long first = timeline.Place(produced, Frames, Rate);
        timeline.Advance(first, Frames);
        long second = timeline.Place(produced + 10, Frames, Rate);

        Assert.Equal(12_000, first);
        Assert.Equal(12_000 + Frames, second);
        Assert.Equal(1, _originReads);
    }

    [Fact]
    public void Place_StartsAPacketProducedBeforeTheOriginAtTheOrigin_AndContinuesFromIt()
    {
        RecordingAudioTimeline timeline = Create();

        long first = timeline.Place(Pts(-500), Frames, Rate);
        timeline.Advance(first, Frames);
        long second = timeline.Place(Pts(-490), Frames, Rate);

        Assert.Equal(0, first);
        Assert.Equal(Frames, second);
        Assert.Equal(0, timeline.GapSamples);
    }

    [Fact]
    public void Place_ContinuesFromThePreviousPacket_WhenTheTimestampDriftsByLessThanAPacket()
    {
        RecordingAudioTimeline timeline = Create();
        _clock.Advance(TimeSpan.FromSeconds(6));
        long first = timeline.Place(Pts(5000), Frames, Rate);
        timeline.Advance(first, Frames);

        // 19 ms after the first packet is 912 samples, within one packet of the 480 already placed.
        long second = timeline.Place(Pts(5019), Frames, Rate);

        Assert.Equal(240_000, first);
        Assert.Equal(first + Frames, second);
        Assert.Equal(0, timeline.GapSamples);
    }

    [Fact]
    public void Place_PreservesAGapLargerThanAPacket_AsSilenceTheNextPacketEstablishes()
    {
        RecordingAudioTimeline timeline = Create();
        _clock.Advance(TimeSpan.FromSeconds(6));
        long first = timeline.Place(Pts(5000), Frames, Rate);
        timeline.Advance(first, Frames);

        long second = timeline.Place(Pts(5100), Frames, Rate);

        Assert.Equal(first + 4800, second);
        Assert.Equal(4800 - Frames, timeline.GapSamples);
        Assert.Equal(2 * Frames, timeline.Samples);
        Assert.Equal(2, timeline.Packets);
    }

    [Fact]
    public void Place_StartsANewEpochOnABackwardsClockJump_WithoutRewindingPlacedSamples()
    {
        RecordingAudioTimeline timeline = Create();
        _clock.Advance(TimeSpan.FromSeconds(6));
        long first = timeline.Place(Pts(5000), Frames, Rate);
        timeline.Advance(first, Frames);
        long second = timeline.Place(Pts(5010), Frames, Rate);
        timeline.Advance(second, Frames);

        long jumped = timeline.Place(Pts(1000), Frames, Rate);
        timeline.Advance(jumped, Frames);
        long after = timeline.Place(Pts(1010), Frames, Rate);

        Assert.Equal(second + Frames, jumped);
        Assert.Equal(jumped + Frames, after);
        Assert.Equal(2, _originReads);
    }

    [Fact]
    public void BeginStream_ReanchorsTheNextPacket_WhereItWasProducedButNeverBeforePlacedSamples()
    {
        RecordingAudioTimeline timeline = Create();
        long first = timeline.Place(Pts(0), Frames, Rate);
        timeline.Advance(first, Frames);
        timeline.EndStream();

        _clock.Advance(TimeSpan.FromSeconds(3));
        timeline.BeginStream();
        long restarted = timeline.Place(Pts(2000), Frames, Rate);
        Assert.Equal(96_000, restarted);

        timeline.Advance(restarted, Frames);
        timeline.BeginStream();
        Assert.Equal(restarted + Frames, timeline.Place(Pts(0), Frames, Rate));
    }

    [Fact]
    public void Place_WithoutAdvance_LeavesTheNextPacketAtTheSamePosition()
    {
        RecordingAudioTimeline timeline = Create();
        long first = timeline.Place(Pts(0), Frames, Rate);

        // A packet the encoder refused does not move the timeline.
        Assert.Equal(first, timeline.Place(Pts(0), Frames, Rate));
    }

    [Fact]
    public void Describe_ReportsTheCountsAndTheSourceDuration()
    {
        RecordingAudioTimeline timeline = Create();
        Assert.Equal("Audio samples=0, gaps=0, packets=0, source duration=ms", timeline.Describe());

        long first = timeline.Place(Pts(0), Frames, Rate);
        timeline.Advance(first, Frames);
        _ = timeline.Place(Pts(100), Frames, Rate);

        Assert.Equal("Audio samples=960, gaps=4320, packets=2, source duration=100ms", timeline.Describe());
    }

    [Fact]
    public void Create_RejectsAMissingClockOrOrigin()
    {
        Assert.Throws<ArgumentNullException>(() => RecordingAudioTimeline.Create(null!, () => 0));
        Assert.Throws<ArgumentNullException>(() => RecordingAudioTimeline.Create(_clock, null!));
    }

    /// <summary>Gets the timestamp of a packet produced at a time after the recording's origin.</summary>
    /// <param name="millisecondsAfterOrigin">When the packet was produced, relative to the origin.</param>
    /// <returns>The packet's timestamp in milliseconds on the clock's timestamp base.</returns>
    private long Pts(long millisecondsAfterOrigin) =>
        (_origin / (_clock.TimestampFrequency / 1000)) + millisecondsAfterOrigin;

    private RecordingAudioTimeline Create() => RecordingAudioTimeline.Create(_clock, () =>
    {
        _originReads++;
        return _origin;
    });
}
