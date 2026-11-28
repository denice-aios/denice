// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Recording;
using Denice.CrossPlatform.Recording;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux recorder's audio branch description: the bundled elements in link order, the mixer's caps, the sample-exact
/// buffer timing, and the recording-start failure that names a missing element. Pure, so it runs on every leg.
/// </summary>
public sealed class RecordingAudioBranchTests
{
    [Fact]
    public void Elements_AreTheBundledAppsrcConvertAacEncoderAndParserInLinkOrder()
    {
        Assert.Equal(
            new[]
            {
                new GstElementSpec("appsrc", "libgstapp.so", "browser-audio-input"),
                new GstElementSpec("audioconvert", "libgstaudioconvert.so", "audio-converter"),
                new GstElementSpec("avenc_aac", "libgstlibav.so", "audio-encoder"),
                new GstElementSpec("aacparse", "libgstaudioparsers.so", "audio-parser"),
            },
            RecordingAudioBranch.Elements);
        Assert.Equal("audio/x-raw,format=F32LE,rate=48000,channels=2,layout=interleaved,channel-mask=(bitmask)0x3", RecordingAudioBranch.Caps);
    }

    [Fact]
    public void StartFailure_NamesTheMissingElementAndItsPluginAndKeepsTheCause()
    {
        var cause = new NotSupportedException("The packaged GStreamer runtime has no usable avenc_aac factory.");

        InvalidOperationException failure = RecordingAudioBranch.StartFailure(RecordingAudioBranch.Elements[2], cause);

        Assert.Equal("Recording cannot start: its audio track needs the GStreamer element avenc_aac from libgstlibav.so, which is unavailable (The packaged GStreamer runtime has no usable avenc_aac factory.).", failure.Message);
        Assert.Same(cause, failure.InnerException);
    }

    [Theory]
    [InlineData(0L, 0UL)]
    [InlineData(48_000L, 1_000_000_000UL)]
    [InlineData(1L, 20_833UL)]
    [InlineData(17_280_000_000L, 360_000_000_000_000UL)]
    public void Nanoseconds_IsTheSamplePositionAt48Kilohertz(long position, ulong expected) =>
        Assert.Equal(expected, RecordingAudioBranch.Nanoseconds(position));

    [Fact]
    public void Duration_OfConsecutiveBlocks_AddsUpToTheEndTimeWithoutDrift()
    {
        ulong total = 0;
        long position = 0;
        for (int block = 0; block < 10_000; block++)
        {
            int frames = block % 3 == 0 ? AudioWritePlanner.SilenceBlockFrames : 441;
            total += RecordingAudioBranch.Duration(position, frames);
            position += frames;
        }

        Assert.Equal(RecordingAudioBranch.Nanoseconds(position), total);
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingAudioBranch.Nanoseconds(-1));
    }

    [Theory]
    [InlineData(0UL, 0L)]
    [InlineData(20_833UL, 0L)]
    [InlineData(20_834UL, 1L)]
    [InlineData(2_000_000_000UL, 96_000L)]
    [InlineData(3_600_000_000_000UL, 172_800_000L)]
    [InlineData(360_000_000_000_000UL, 17_280_000_000L)]
    public void SamplePosition_IsTheFirstSampleAtAVideoTimestamp(ulong nanoseconds, long expected) =>
        Assert.Equal(expected, RecordingAudioBranch.SamplePosition(nanoseconds));
}
