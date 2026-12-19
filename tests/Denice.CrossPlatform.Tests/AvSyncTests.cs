// Copyright (c) Denice.ai. All rights reserved.

using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The sync check's measurements (<see cref="AvSync"/>) on made-up recordings: the tone's start found among other sound,
/// the tone's start taken at its onset when a pause interrupts it, the flash's first frame found to the
/// millisecond, a tone too late, too early or interrupted failing the check, and no tone or no flash failing the check.
/// </summary>
public sealed class AvSyncTests
{
    private const int Width = 64;
    private const int Height = 36;

    [Fact]
    public void TheToneStartsWhereItIsFirstLoudNotWhereOtherSoundIs()
    {
        float[] left = new float[AvSync.SampleRate * 3];
        Write(left, 0.2, 0.6, 440, 0.8);
        Write(left, 1.5, 1.8, AvSync.ToneHz, 0.5);

        AvSync.ToneSeconds(left).Start.Should().BeApproximately(1.5, 0.004, "the 3 kHz tone starts at 1.5 s; the louder 440 Hz sound before it is not the tone");
    }

    [Fact]
    public void TheToneEndsWhereItIsLastLoud()
    {
        float[] left = new float[AvSync.SampleRate * 3];
        Write(left, 1.5, 1.8, AvSync.ToneHz, 0.5);
        Write(left, 2.0, 2.4, 440, 0.8);

        AvSync.ToneSeconds(left).End.Should().BeApproximately(1.8, 0.004, "the 3 kHz tone stops at 1.8 s; the 440 Hz sound after it is not the tone");
    }

    [Fact]
    public void AToneThatPlaysThroughIsInSyncWithItsFlash()
    {
        float[] left = new float[AvSync.SampleRate * 3];
        Write(left, 1.5, 1.8, AvSync.ToneHz, 0.5);

        AvSync.ToneSpan tone = AvSync.ToneSeconds(left);

        tone.Gaps.Should().BeEmpty("the tone plays without a break");
        AvSync.SyncFailure(tone, 1.52, 1.82).Should().BeNull("the tone starts 20 ms before the flash, within the limits");
    }

    [Fact]
    public void AnInterruptedToneStartsAtItsOnsetAndFailsAsInterrupted()
    {
        // Run 50181769441, second pass (macOS arm64): the tone played 180 ms, stopped for 63 ms while the whole process
        // stalled, then played the rest; its loudest part was after the gap, and the check reported it 207 ms late.
        float[] left = new float[AvSync.SampleRate * 3];
        Write(left, 1.5, 1.68, AvSync.ToneHz, 0.4);
        Write(left, 1.74, 1.86, AvSync.ToneHz, 0.5);

        AvSync.ToneSpan tone = AvSync.ToneSeconds(left);

        tone.Start.Should().BeApproximately(1.5, 0.004, "the tone starts at its first loud window, not where its loudest part starts");
        tone.End.Should().BeApproximately(1.86, 0.004);
        tone.Gaps.Should().ContainSingle();
        tone.Gaps[0].Start.Should().BeApproximately(1.68, 0.004);
        tone.Gaps[0].End.Should().BeApproximately(1.74, 0.004);
        AvSync.SyncFailure(tone, 1.536, 1.836).Should().StartWith("A/V sync not measured: tone interrupted: 1680–1740 ms (60 ms of silence, 180 ms after the tone's start)")
            .And.NotContain("out of sync");
    }

    [Fact]
    public void AToneTooLateIsOutOfSync()
    {
        float[] left = new float[AvSync.SampleRate * 3];
        Write(left, 1.5, 1.8, AvSync.ToneHz, 0.5);

        AvSync.SyncFailure(AvSync.ToneSeconds(left), 1.35, 1.65).Should().StartWith("Sound and picture are out of sync: the tone starts 150.0 ms after the flash; allowed -65 to 125 ms.");
    }

    [Fact]
    public void AToneTooEarlyIsOutOfSync()
    {
        float[] left = new float[AvSync.SampleRate * 3];
        Write(left, 1.5, 1.8, AvSync.ToneHz, 0.5);

        AvSync.SyncFailure(AvSync.ToneSeconds(left), 1.6, 1.9).Should().StartWith("Sound and picture are out of sync: the tone starts -100.0 ms after the flash; allowed -65 to 125 ms.");
    }

    [Fact]
    public void NoToneFailsTheCheck()
    {
        float[] left = new float[AvSync.SampleRate];
        Write(left, 0.1, 0.9, 440, 0.8);

        Action find = () => AvSync.ToneSeconds(left);

        find.Should().Throw<Xunit.Sdk.TrueException>().WithMessage("*carries no 3000 Hz tone*");
    }

    [Fact]
    public void TheFlashIsItsFirstWhiteFrameToTheMillisecond()
    {
        AvSync.FlashSeconds(time => Frame(time >= 2.3417 ? (byte)255 : (byte)20), 2.4).Should().BeApproximately(2.3417, 0.001);
    }

    [Fact]
    public void TheFlashEndsAtItsFirstFrameThatIsNotWhiteToTheMillisecond()
    {
        AvSync.FlashEndSeconds(time => Frame(time >= 2.3417 && time < 2.5253 ? (byte)255 : (byte)20), 2.3417).Should().BeApproximately(2.5253, 0.001);
    }

    [Fact]
    public void AFlashThatDoesNotEndFailsTheCheck()
    {
        Action find = () => AvSync.FlashEndSeconds(_ => Frame(255), 2.3417);

        find.Should().Throw<Xunit.Sdk.TrueException>().WithMessage("*does not end within 1 s*");
    }

    [Fact]
    public void AFlashWhoseEndIsInSyncHadItsFirstFramesHeld()
    {
        // Run 49978962917 (macOS arm64): the tone started 135.9 ms before the flash's first frame but ended with its last.
        AvSync.Cause(-135.9, 6).Should().StartWith("The flash's end is in sync, so its first frames reached the recording late while the sound did not move");
    }

    [Fact]
    public void AFlashOutAtBothEndsIsTheWholePictureShifted()
    {
        AvSync.Cause(-135.9, -130).Should().StartWith("The flash's end is out of sync too, so the whole picture is shifted");
    }

    [Fact]
    public void NoFlashNearTheToneFailsTheCheck()
    {
        Action find = () => AvSync.FlashSeconds(time => Frame(time >= 5 ? (byte)255 : (byte)20), 2.4);

        find.Should().Throw<Xunit.Sdk.TrueException>().WithMessage("*no white flash within 0.6 s*");
    }

    private static LumaFrame Frame(byte luma)
    {
        byte[] pixels = new byte[Width * Height];
        Array.Fill(pixels, luma);
        return new LumaFrame(Width, Height, pixels);
    }

    private static void Write(float[] left, double from, double to, double hz, double amplitude)
    {
        for (int index = (int)(from * AvSync.SampleRate); index < (int)(to * AvSync.SampleRate); index++)
        {
            left[index] = (float)(amplitude * Math.Sin(2 * Math.PI * hz * index / AvSync.SampleRate));
        }
    }
}
