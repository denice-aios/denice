// Copyright (c) Denice.ai. All rights reserved.

using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The tone finder the macOS recovery-audio fixture applies to its decoded AAC track, on synthetic channels.</summary>
public sealed class ToneSegmentTests
{
    private const int Rate = 48000;

    [Fact]
    public void ToneSilenceTone_IsTwoTonesAtTheirPitchAndPlace()
    {
        float[] samples = new float[Rate * 7];
        Tone(samples, 0.6, 1, 440);
        Tone(samples, 4.6, 1, 440);
        Noise(samples, 0.0005f);

        IReadOnlyList<ToneSegment> tones = ToneSegment.Find(samples, Rate);

        Assert.Equal(2, tones.Count);
        Assert.All(tones, tone => Assert.InRange(tone.Hertz, 438, 442));
        Assert.All(tones, tone => Assert.InRange(tone.Seconds, 0.98, 1.02));
        Assert.InRange(tones[0].StartSeconds, 0.59, 0.61);
        Assert.InRange(tones[1].StartSeconds - tones[0].EndSeconds, 2.98, 3.02);
    }

    [Fact]
    public void AShortDropoutInsideATone_IsBridged_AndAClickIsNotATone()
    {
        float[] samples = new float[Rate * 3];
        Tone(samples, 0.5, 1, 440);
        Array.Clear(samples, (int)(1.0 * Rate), Rate / 100);
        Tone(samples, 2.5, 0.02, 440);

        IReadOnlyList<ToneSegment> tones = ToneSegment.Find(samples, Rate);

        ToneSegment tone = Assert.Single(tones);
        Assert.InRange(tone.Seconds, 0.98, 1.02);
    }

    [Fact]
    public void AContinuousTone_HasNoDiscontinuity_AndASpliceIsFoundWhereItIs()
    {
        float[] samples = new float[Rate * 2];
        Tone(samples, 0.5, 1, 440);
        ToneSegment clean = Assert.Single(ToneSegment.Find(samples, Rate));
        Assert.Empty(clean.Discontinuities(samples, Rate, 440));

        // Drop a quarter cycle 0.25 s into the tone: the waveform steps where the samples were removed.
        int splice = (int)(0.75 * Rate);
        int quarter = Rate / 440 / 4;
        Array.Copy(samples, splice + quarter, samples, splice, samples.Length - splice - quarter);

        ToneSegment spliced = Assert.Single(ToneSegment.Find(samples, Rate));
        double at = Assert.Single(spliced.Discontinuities(samples, Rate, 440));
        Assert.InRange(at, 0.249, 0.251);
    }

    [Fact]
    public void Silence_HasNoTone()
    {
        Assert.Empty(ToneSegment.Find(new float[Rate], Rate));
    }

    [Fact]
    public void AToneThatRunsToTheEnd_IsFound()
    {
        float[] samples = new float[Rate];
        Tone(samples, 0.5, 0.5, 880);

        ToneSegment tone = Assert.Single(ToneSegment.Find(samples, Rate));

        Assert.InRange(tone.Hertz, 876, 884);
        Assert.InRange(tone.EndSeconds, 0.99, 1.0);
        Assert.Contains("880 Hz", tone.ToString(), StringComparison.Ordinal);
    }

    private static void Tone(float[] samples, double start, double seconds, double hertz)
    {
        int first = (int)(start * Rate);
        int count = (int)(seconds * Rate);
        for (int index = 0; index < count && first + index < samples.Length; index++)
        {
            samples[first + index] = (float)(0.25 * Math.Sin(2 * Math.PI * hertz * index / Rate));
        }
    }

    private static void Noise(float[] samples, float amplitude)
    {
        for (int index = 0; index < samples.Length; index++)
        {
            samples[index] += ((index % 7) - 3) * amplitude / 3;
        }
    }
}
