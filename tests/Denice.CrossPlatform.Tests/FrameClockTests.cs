// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Recording;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The run's frame timeline, shared by every desktop: one origin, and at most one monotonic frame per 60 Hz slot.</summary>
public sealed class FrameClockTests : IDisposable
{
    private readonly PacingClock _clock = new();

    public void Dispose() => _clock.Dispose();

    [Fact]
    public void EachSlotIsTakenOnceAndMissedSlotsAreSkipped()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(_clock);
        FrameClock frames = FrameClock.Start();
        var taken = new List<(long Frame, double Seconds)>();

        Take(frames, taken);
        Take(frames, taken);
        _clock.Advance(TimeSpan.FromMilliseconds(16));
        Take(frames, taken);
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Take(frames, taken);
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        Take(frames, taken);

        taken.Should().Equal((0L, 0d), (1L, 0.017), (7L, 0.117));
        frames.Elapsed.Should().Be(TimeSpan.FromMilliseconds(117));
        frames.FramesPerSecond.Should().Be(FrameClock.DefaultFramesPerSecond);
    }

    [Fact]
    public void TheTimelineKeepsItsOriginAndRate()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(_clock);
        long origin = _clock.GetTimestamp();

        FrameClock frames = FrameClock.Start(framesPerSecond: 50);
        _clock.Advance(TimeSpan.FromMilliseconds(50));

        frames.OriginTimestamp.Should().Be(origin);
        frames.TryNextFrame(out long frame, out _).Should().BeTrue();
        frame.Should().Be(2);
    }

    [Fact]
    public void ArgumentsAreChecked()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(_clock);
        ((Action)(() => FrameClock.Start(0))).Should().Throw<ArgumentOutOfRangeException>();
    }

    private static void Take(FrameClock frames, List<(long Frame, double Seconds)> taken)
    {
        if (frames.TryNextFrame(out long frame, out double seconds))
        {
            taken.Add((frame, Math.Round(seconds, 3)));
        }
    }
}
