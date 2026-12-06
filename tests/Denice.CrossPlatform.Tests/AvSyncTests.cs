// Copyright (c) Denice.ai. All rights reserved.

using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The sync check's measurements (<see cref="AvSync"/>) on made-up recordings: the tone's start found among other sound,
/// the flash's first frame found to the millisecond, and no tone or no flash failing the check.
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

        AvSync.ToneOnsetSeconds(left).Should().BeApproximately(1.5, 0.004, "the 3 kHz tone starts at 1.5 s; the louder 440 Hz sound before it is not the tone");
    }

    [Fact]
    public void NoToneFailsTheCheck()
    {
        float[] left = new float[AvSync.SampleRate];
        Write(left, 0.1, 0.9, 440, 0.8);

        Action find = () => AvSync.ToneOnsetSeconds(left);

        find.Should().Throw<Xunit.Sdk.TrueException>().WithMessage("*carries no 3000 Hz tone*");
    }

    [Fact]
    public void TheFlashIsItsFirstWhiteFrameToTheMillisecond()
    {
        AvSync.FlashSeconds(time => Frame(time >= 2.3417 ? (byte)255 : (byte)20), 2.4).Should().BeApproximately(2.3417, 0.001);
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
