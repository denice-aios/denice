// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The mixer's clock converts host nanoseconds to frames at 48 kHz and back, exactly, at any uptime: a Mac's host clock counts
/// nanoseconds since boot, so a run days after boot reads values whose product with the rate does not fit a long.
/// </summary>
public sealed class MixerClockTests
{
    // A Mac host clock read in a real run, about 103 hours after boot.
    private const long MacHostNanoseconds = 372_366_687_637_584;

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(20_833L, 1L)]
    [InlineData(1_000_000_000L, 48_000L)]
    [InlineData(MacHostNanoseconds, 17_873_601_007L)]
    [InlineData(MacHostNanoseconds - 2_167L, 17_873_601_007L)]
    [InlineData(MacHostNanoseconds - 2_168L, 17_873_601_006L)]
    public void AMoment_IsTheNearestFrame_AtAnyUptime(long nanoseconds, long frame) =>
        MixerClock.Frame(nanoseconds).Should().Be(frame);

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(47_999L)]
    [InlineData(17_873_601_006L)]
    [InlineData(400_000_000_000_000L)]
    public void EachFramesMoment_GivesThatFrameBack_AndLiesWithinOneNanosecondOfItsExactStart(long frame)
    {
        long nanoseconds = MixerClock.Nanoseconds(frame);

        MixerClock.Frame(nanoseconds).Should().Be(frame);
        (((decimal)frame * 1_000_000_000m / 48_000m) - nanoseconds).Should().BeInRange(0m, 1m, "the moment is the frame's exact start, rounded down");
    }

    [Fact]
    public void TheRealMacMoment_RoundTripsThroughItsFrame()
    {
        long frame = MixerClock.Frame(MacHostNanoseconds);
        MixerClock.Nanoseconds(frame).Should().Be(372_366_687_645_833L);
        MixerClock.Nanoseconds(17_873_601_006L).Should().Be(372_366_687_625_000L);
    }

    [Fact]
    public void YearsOfUptime_ConvertWithoutOverflow()
    {
        const long years = 200L * 365 * 24 * 3600 * 1_000_000_000;
        long frame = MixerClock.Frame(years);

        frame.Should().Be(years / 125_000 * 6);
        MixerClock.Nanoseconds(frame).Should().Be(years);
    }

    [Fact]
    public void Converting_AllocatesNothing_SoTheAudioThreadCanUseIt()
    {
        long sum = MixerClock.Frame(MacHostNanoseconds) + MixerClock.Nanoseconds(1);
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        for (long step = 0; step < 1000; step++)
        {
            sum += MixerClock.Frame(MacHostNanoseconds + step) + MixerClock.Nanoseconds(17_873_601_006L + step);
        }

        (System.GC.GetAllocatedBytesForCurrentThread() - before).Should().Be(0);
        sum.Should().BePositive();
    }
}
