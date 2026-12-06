// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Recording;
using Denice.TestHelpers;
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
        using TestLayer layer = Begin();
        Assert.Equal(0, RecordingAudioTimeline.FrameSamplePosition(0, 60));
        Assert.Equal(800, RecordingAudioTimeline.FrameSamplePosition(1, 60));
        Assert.Equal(48000, RecordingAudioTimeline.FrameSamplePosition(60, 60));
        Assert.Equal(1600, RecordingAudioTimeline.FrameSamplePosition(1, 30));
    }

    [Fact]
    public void Stream_IsInactiveUntilBegunOrAPacketArrives_AndInactiveAgainAfterEnd()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();
        Assert.False(timeline.IsStreamActive);

        timeline.BeginStream();
        Assert.True(timeline.IsStreamActive);

        timeline.EndStream();
        Assert.False(timeline.IsStreamActive);

        _ = Place(timeline, Pts(0));
        Assert.True(timeline.IsStreamActive);
    }

    [Fact]
    public void Place_AnchorsTheFirstPacketWhereItWasProduced_NotWhereItWasDelivered_ReadingTheOriginOnlyThen()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();
        _clock.Advance(TimeSpan.FromMilliseconds(250));
        long produced = Pts(250);

        // The mixer queued the packet for 100 ms before the main thread delivered it.
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(0, _originReads);
        long first = Place(timeline, produced);
        timeline.Advance(first, Frames);
        long second = Place(timeline, produced + 10);

        Assert.Equal(12_000, first);
        Assert.Equal(12_000 + Frames, second);
        Assert.Equal(1, _originReads);
    }

    [Fact]
    public void Place_StartsAPacketProducedBeforeTheOriginAtTheOrigin_AndContinuesFromIt()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();

        long first = Place(timeline, Pts(-500));
        timeline.Advance(first, Frames);
        long second = Place(timeline, Pts(-490));

        Assert.Equal(0, first);
        Assert.Equal(Frames, second);
        Assert.Equal(0, timeline.GapSamples);
    }

    [Fact]
    public void Place_ContinuesFromThePreviousPacket_WhenTheTimestampDriftsByLessThanAPacket()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();
        _clock.Advance(TimeSpan.FromSeconds(6));
        long first = Place(timeline, Pts(5000));
        timeline.Advance(first, Frames);

        // 19 ms after the first packet is 912 samples, within one packet of the 480 already placed.
        long second = Place(timeline, Pts(5019));

        Assert.Equal(240_000, first);
        Assert.Equal(first + Frames, second);
        Assert.Equal(0, timeline.GapSamples);
    }

    [Fact]
    public void Place_PreservesAGapLargerThanAPacket_AsSilenceTheNextPacketEstablishes()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();
        _clock.Advance(TimeSpan.FromSeconds(6));
        long first = Place(timeline, Pts(5000));
        timeline.Advance(first, Frames);

        long second = Place(timeline, Pts(5100));

        Assert.Equal(first + 4800, second);
        Assert.Equal(4800 - Frames, timeline.GapSamples);
        Assert.Equal(2 * Frames, timeline.Samples);
        Assert.Equal(2, timeline.Packets);
    }

    [Fact]
    public void Place_StartsANewEpochOnABackwardsClockJump_WithoutRewindingPlacedSamples()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();
        _clock.Advance(TimeSpan.FromSeconds(6));
        long first = Place(timeline, Pts(5000));
        timeline.Advance(first, Frames);
        long second = Place(timeline, Pts(5010));
        timeline.Advance(second, Frames);

        long jumped = Place(timeline, Pts(1000));
        timeline.Advance(jumped, Frames);
        long after = Place(timeline, Pts(1010));

        Assert.Equal(second + Frames, jumped);
        Assert.Equal(jumped + Frames, after);
        Assert.Equal(2, _originReads);
    }

    [Fact]
    public void BeginStream_ReanchorsTheNextPacket_WhereItWasProducedButNeverBeforePlacedSamples()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();
        long first = Place(timeline, Pts(0));
        timeline.Advance(first, Frames);
        timeline.EndStream();

        _clock.Advance(TimeSpan.FromSeconds(3));
        timeline.BeginStream();
        long restarted = Place(timeline, Pts(2000));
        Assert.Equal(96_000, restarted);

        timeline.Advance(restarted, Frames);
        timeline.BeginStream();
        Assert.Equal(restarted + Frames, Place(timeline, Pts(0)));
    }

    [Fact]
    public void Place_WithoutAdvance_LeavesTheNextPacketAtTheSamePosition()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();
        long first = Place(timeline, Pts(0));

        // A packet the encoder refused does not move the timeline.
        Assert.Equal(first, Place(timeline, Pts(0)));
    }

    [Fact]
    public void Describe_ReportsTheCountsAndTheSourceDuration()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();
        Assert.Equal("Audio samples=0, gaps=0, trimmed=0, packets=0, source duration=ms", timeline.Describe());

        long first = Place(timeline, Pts(0));
        timeline.Advance(first, Frames);
        _ = Place(timeline, Pts(100));

        Assert.Equal("Audio samples=960, gaps=4320, trimmed=0, packets=2, source duration=100ms", timeline.Describe());
    }

    [Fact]
    public void Place_TrimsTheLeadingFramesOfAPacketThatStartsBeforeCommittedAudio_InsteadOfOverlappingIt()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();
        _clock.Advance(TimeSpan.FromSeconds(2));

        // Produced at 1.2 s (57 600 samples), where the track already holds 7 more samples (millisecond timestamps).
        RecordingAudioTimeline.Placement first = timeline.Place(Pts(1200), Frames, Rate, 57_607);
        timeline.Advance(first.Position, Frames);
        RecordingAudioTimeline.Placement second = timeline.Place(Pts(1210), Frames, Rate, 57_607);

        Assert.Equal(new RecordingAudioTimeline.Placement(57_600, 7), first);
        Assert.Equal(new RecordingAudioTimeline.Placement(57_600 + Frames, 0), second);
        Assert.Equal(7, timeline.TrimmedSamples);
        Assert.Equal((2 * Frames) - 7, timeline.Samples);
        Assert.Equal("Audio samples=953, gaps=0, trimmed=7, packets=2, source duration=10ms", timeline.Describe());
    }

    [Fact]
    public void Place_TrimsAPacketEntirelyCoveredByCommittedAudio_AndKeepsTheEpochOnItsProducedTimes()
    {
        using TestLayer layer = Begin();
        RecordingAudioTimeline timeline = Create();
        _clock.Advance(TimeSpan.FromSeconds(2));

        RecordingAudioTimeline.Placement first = timeline.Place(Pts(1000), Frames, Rate, 48_000 + Frames);
        timeline.Advance(first.Position, Frames);
        RecordingAudioTimeline.Placement second = timeline.Place(Pts(1010), Frames, Rate, 48_000 + Frames);

        Assert.Equal(new RecordingAudioTimeline.Placement(48_000, Frames), first);
        Assert.Equal(new RecordingAudioTimeline.Placement(48_000 + Frames, 0), second);
        Assert.Equal(Frames, timeline.Samples);
    }

    [Fact]
    public void Create_RejectsAMissingOrigin()
    {
        using TestLayer layer = Begin();
        Assert.Throws<ArgumentNullException>(() => RecordingAudioTimeline.Create(null!));
    }

    private static long Place(RecordingAudioTimeline timeline, long ptsMilliseconds)
    {
        RecordingAudioTimeline.Placement placement = timeline.Place(ptsMilliseconds, Frames, Rate, 0);
        Assert.Equal(0, placement.TrimmedFrames);
        return placement.Position;
    }

    /// <summary>Begins the test's layer, with the test's clock.</summary>
    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(_clock);

    /// <summary>Gets the timestamp of a packet produced at a time after the recording's origin.</summary>
    /// <param name="millisecondsAfterOrigin">When the packet was produced, relative to the origin.</param>
    /// <returns>The packet's timestamp in milliseconds on the clock's timestamp base.</returns>
    private long Pts(long millisecondsAfterOrigin) =>
        (_origin / (_clock.TimestampFrequency / 1000)) + millisecondsAfterOrigin;

    private RecordingAudioTimeline Create() => RecordingAudioTimeline.Create(() =>
    {
        _originReads++;
        return _origin;
    });
}
