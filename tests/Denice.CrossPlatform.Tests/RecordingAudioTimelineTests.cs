// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Recording;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The shared recording audio timeline, driven through a fixed recording clock on every OS.</summary>
public sealed class RecordingAudioTimelineTests
{
    private const int Rate = RecordingAudioTimeline.SampleRate;
    private const int Frames = 480;

    private TimeSpan _elapsed;
    private int _clockReads;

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

        _ = timeline.Place(1000, Frames, Rate);
        Assert.True(timeline.IsStreamActive);
    }

    [Fact]
    public void Place_AnchorsTheFirstPacketToTheRecordingClock_ReadingItOnlyThen()
    {
        _elapsed = TimeSpan.FromMilliseconds(250);
        RecordingAudioTimeline timeline = Create();
        Assert.Equal(0, _clockReads);

        long first = timeline.Place(100_000, Frames, Rate);
        timeline.Advance(first, Frames);
        long second = timeline.Place(100_010, Frames, Rate);

        Assert.Equal(12_000, first);
        Assert.Equal(12_000 + Frames, second);
        Assert.Equal(1, _clockReads);
    }

    [Fact]
    public void Place_ContinuesFromThePreviousPacket_WhenTheTimestampDriftsByLessThanAPacket()
    {
        RecordingAudioTimeline timeline = Create();
        long first = timeline.Place(5000, Frames, Rate);
        timeline.Advance(first, Frames);

        // 19 ms after the first packet is 912 samples, within one packet of the 480 already placed.
        long second = timeline.Place(5019, Frames, Rate);

        Assert.Equal(first + Frames, second);
        Assert.Equal(0, timeline.GapSamples);
    }

    [Fact]
    public void Place_PreservesAGapLargerThanAPacket_AsSilenceTheNextPacketEstablishes()
    {
        RecordingAudioTimeline timeline = Create();
        long first = timeline.Place(5000, Frames, Rate);
        timeline.Advance(first, Frames);

        long second = timeline.Place(5100, Frames, Rate);

        Assert.Equal(first + 4800, second);
        Assert.Equal(4800 - Frames, timeline.GapSamples);
        Assert.Equal(2 * Frames, timeline.Samples);
        Assert.Equal(2, timeline.Packets);
    }

    [Fact]
    public void Place_StartsANewEpochOnABackwardsClockJump_WithoutRewindingPlacedSamples()
    {
        RecordingAudioTimeline timeline = Create();
        long first = timeline.Place(5000, Frames, Rate);
        timeline.Advance(first, Frames);
        long second = timeline.Place(5010, Frames, Rate);
        timeline.Advance(second, Frames);

        long jumped = timeline.Place(1000, Frames, Rate);
        timeline.Advance(jumped, Frames);
        long after = timeline.Place(1010, Frames, Rate);

        Assert.Equal(second + Frames, jumped);
        Assert.Equal(jumped + Frames, after);
        Assert.Equal(2, _clockReads);
    }

    [Fact]
    public void BeginStream_ReanchorsTheNextPacket_AtTheRecordingClockButNeverBeforePlacedSamples()
    {
        RecordingAudioTimeline timeline = Create();
        long first = timeline.Place(5000, Frames, Rate);
        timeline.Advance(first, Frames);
        timeline.EndStream();

        _elapsed = TimeSpan.FromSeconds(2);
        timeline.BeginStream();
        long restarted = timeline.Place(900_000, Frames, Rate);
        Assert.Equal(96_000, restarted);

        timeline.Advance(restarted, Frames);
        _elapsed = TimeSpan.Zero;
        timeline.BeginStream();
        Assert.Equal(restarted + Frames, timeline.Place(1, Frames, Rate));
    }

    [Fact]
    public void Place_WithoutAdvance_LeavesTheNextPacketAtTheSamePosition()
    {
        RecordingAudioTimeline timeline = Create();
        long first = timeline.Place(5000, Frames, Rate);

        // A packet the encoder refused does not move the timeline.
        Assert.Equal(first, timeline.Place(5000, Frames, Rate));
    }

    [Fact]
    public void Describe_ReportsTheCountsAndTheSourceDuration()
    {
        RecordingAudioTimeline timeline = Create();
        Assert.Equal("Audio samples=0, gaps=0, packets=0, source duration=ms", timeline.Describe());

        long first = timeline.Place(5000, Frames, Rate);
        timeline.Advance(first, Frames);
        _ = timeline.Place(5100, Frames, Rate);

        Assert.Equal("Audio samples=960, gaps=4320, packets=2, source duration=100ms", timeline.Describe());
    }

    [Fact]
    public void Create_RejectsAMissingClock() =>
        Assert.Throws<ArgumentNullException>(() => RecordingAudioTimeline.Create(null!));

    private RecordingAudioTimeline Create() => RecordingAudioTimeline.Create(() =>
    {
        _clockReads++;
        return _elapsed;
    });
}
