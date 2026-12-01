// Copyright (c) Denice.ai. All rights reserved.

using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The lossy ramp check the Linux desktop recording fixture applies to its decoded AAC track, on synthetic channels.</summary>
public sealed class LossyRampAnalysisTests
{
    private const int Rate = 48000;
    private const double LeadToAfter = 2.4;
    private const double AfterToTail = 0.7;
    private const int Lead = 9600;

    [Fact]
    public void ThreeCompleteRampsAtThePagesSpacing_Pass_EvenWithCodecSizedError()
    {
        float[] samples = Recording(noise: 0.001f);

        Assert.Empty(LossyRampAnalysis.CheckLeadGapAfterTail(samples, LeadToAfter, AfterToTail));
        List<LossyRampAnalysis.Segment> segments = LossyRampAnalysis.Find(samples);
        Assert.All(segments, segment => Assert.InRange(segment.RmsError, 0, LossyRampAnalysis.RmsBound));
        Assert.InRange(segments[0].RampStart, Lead - 2, Lead + 2);
    }

    [Fact]
    public void ALostLead_IsReported()
    {
        float[] samples = Recording(leadLost: 600);

        Assert.Contains(LossyRampAnalysis.CheckLeadGapAfterTail(samples, LeadToAfter, AfterToTail), failure => failure.Contains("lead ramp is not present from its start", StringComparison.Ordinal));
    }

    [Fact]
    public void SoundInTheSilentGap_IsReported()
    {
        float[] samples = Recording();
        int gap = Lead + AudioProofPage.RampSamples + Rate;
        for (int index = 0; index < 100; index++)
        {
            samples[gap + index] = 0.01f;
        }

        Assert.Contains(LossyRampAnalysis.CheckLeadGapAfterTail(samples, LeadToAfter, AfterToTail), failure => failure.Contains("found 4 sounding segments", StringComparison.Ordinal));
    }

    [Fact]
    public void ATailCutByTheRecordingsEnd_IsReported()
    {
        float[] full = Recording();
        int tailStart = Lead + (int)((LeadToAfter + AfterToTail) * Rate);
        float[] samples = full.AsSpan(0, tailStart + (AudioProofPage.RampSamples / 2)).ToArray();

        List<string> failures = LossyRampAnalysis.CheckLeadGapAfterTail(samples, LeadToAfter, AfterToTail);

        Assert.Contains(failures, failure => failure.Contains("tail ramp does not match the full ramp", StringComparison.Ordinal));
        Assert.Contains(failures, failure => failure.Contains("tail ramp is not complete", StringComparison.Ordinal));
    }

    [Fact]
    public void ARampOutsideTheOnsetTolerance_IsReported()
    {
        float[] samples = Recording(afterShift: LossyRampAnalysis.OnsetTolerance + 480);

        Assert.Contains(LossyRampAnalysis.CheckLeadGapAfterTail(samples, LeadToAfter, AfterToTail), failure => failure.Contains("after-silence ramp starts", StringComparison.Ordinal));
    }

    [Fact]
    public void ARampWithinTheOnsetTolerance_Passes()
    {
        float[] samples = Recording(afterShift: LossyRampAnalysis.OnsetTolerance - 240);

        Assert.Empty(LossyRampAnalysis.CheckLeadGapAfterTail(samples, LeadToAfter, AfterToTail));
    }

    [Fact]
    public void TheToleranceIsOneMixerCyclePlusOneAacFrame_AndAnIntactLeadStartsAtRampIndex77()
    {
        Assert.InRange(LossyRampAnalysis.OnsetTolerance, 240 + 1024, 1440);
        Assert.Equal(76, LossyRampAnalysis.IntactStartIndex);
        Assert.Equal(76 + 192, LossyRampAnalysis.LeadStartLimit);
    }

    // A 5 s channel: lead at 0.2 s, after-silence ramp 2.4 s later, tail 0.7 s after that; deterministic codec-sized error.
    private static float[] Recording(float noise = 0, int leadLost = 0, int afterShift = 0)
    {
        float[] samples = new float[5 * Rate];
        Place(samples, Lead, leadLost);
        Place(samples, Lead + (int)(LeadToAfter * Rate) + afterShift, 0);
        Place(samples, Lead + (int)((LeadToAfter + AfterToTail) * Rate), 0);
        for (int index = 0; index < samples.Length; index++)
        {
            if (samples[index] != 0)
            {
                samples[index] += noise * (float)Math.Sin(index * 0.37);
            }
        }

        return samples;
    }

    private static void Place(float[] samples, int start, int lost)
    {
        for (int index = lost; index < AudioProofPage.RampSamples; index++)
        {
            samples[start + index] = RampAnalysis.Expected(index);
        }
    }
}
