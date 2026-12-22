// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.Desktop.Audio;
using Xunit;

namespace Denice.CrossPlatform.Tests;

public sealed class BrowserAudioTests
{
    [Fact]
    public void LinearResampler_DoublesTheRateAlongTheSameLine()
    {
        var resampler = new LinearResampler(24000, 48000);
        float[] ramp = [.. Enumerable.Range(0, 100).Select(i => i / 100f)];
        float[] output = resampler.Process(ramp);
        Assert.InRange(output.Length, 197, 199);
        for (int index = 0; index < output.Length; index++)
        {
            Assert.Equal(index / 200f, output[index], 5);
        }
    }

    [Fact]
    public void LinearResampler_SplitBuffersMatchOneBuffer()
    {
        float[] source = [.. Enumerable.Range(0, 2205).Select(i => MathF.Sin(i * 0.05f))];
        float[] whole = new LinearResampler(22050, 48000).Process(source);
        var split = new LinearResampler(22050, 48000);
        float[] parts = [.. split.Process(source.AsSpan(0, 700)), .. split.Process(source.AsSpan(700, 1)), .. split.Process(source.AsSpan(701))];
        Assert.Equal(whole.Length, parts.Length);
        for (int index = 0; index < whole.Length; index++)
        {
            Assert.Equal(whole[index], parts[index], 5);
        }
    }

    [Fact]
    public void LinearResampler_KeepsAConstantSignalConstant()
    {
        float[] output = new LinearResampler(22050, 48000).Process(Enumerable.Repeat(0.25f, 512).ToArray());
        Assert.All(output, sample => Assert.Equal(0.25f, sample, 6));
    }

    [Fact]
    public void LinearResampler_RejectsANonPositiveRate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearResampler(0, 48000));
    }
}
