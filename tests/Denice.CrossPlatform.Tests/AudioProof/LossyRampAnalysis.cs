// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Finds the proof page's ramps in one decoded channel of a lossy (AAC) recording, where exact sample equality
/// (<see cref="RampAnalysis"/>) is impossible. It follows the macOS validation's mp4-ramps.py: a sounding segment starts
/// where |v| first exceeds 0.002 and ends after more than 2400 quiet samples; its first level gives the ramp index it
/// starts at; and it is compared with the ideal full ramp by RMS error at the best lag within ±64 samples, sampled every
/// 16th sample.
/// </summary>
internal static class LossyRampAnalysis
{
    /// <summary>The level above which a sample sounds.</summary>
    internal const float Threshold = 0.002f;

    /// <summary>
    /// The largest RMS error against the ideal ramp that still counts as the ramp. The macOS validation's AAC recordings of
    /// the same ramp measured 0.0011 and 0.0002 (docs/prototype-mvp-progress.md, "CEF loopback with the capturer already
    /// running") and 0.00072–0.00074 (run 20261128-123354-rate441); speech, a denser signal, measured 0.0032–0.0035. Linux
    /// encodes with FFmpeg's native AAC encoder at 128 kbit/s rather than AudioToolbox, so the bound keeps about 4.5 times the
    /// worst observed ramp error. A missing, silent or misplaced ramp is far outside it (the ramp's own RMS is about 0.29).
    /// </summary>
    internal const double RmsBound = 0.005;

    /// <summary>
    /// The onset-to-onset tolerance between ramps (±30 ms at 48 kHz): one mixer cycle (240 frames, 5 ms), by which a
    /// stream's packets are placed on the recording timeline, plus one AAC frame (1024 samples, 21.3 ms), the codec's time
    /// granularity and the widest pre-echo that can move a detected onset. It is not a latency bar: only relative times are
    /// compared, so AAC priming, a constant offset at the track start, cancels.
    /// </summary>
    internal const int OnsetTolerance = 1440;

    /// <summary>The samples one AAC frame spreads a ramp's abrupt end over, allowed beyond the ramp's length.</summary>
    internal const int AacFrame = 1024;

    private const int QuietSplit = 2400;
    private const int MaxLag = 64;
    private const int Stride = 16;
    private const int SampleRate = 48000;
    private const double Step = 0.5 / AudioProofPage.RampSamples;

    /// <summary>Gets the ramp index an intact ramp first exceeds <see cref="Threshold"/> at (about 77).</summary>
    internal static int IntactStartIndex => (int)Math.Round(Threshold / Step) - 1;

    /// <summary>Gets the ramp index a lead may start at and still be intact: the RMS bound's worth of level above an intact start.</summary>
    internal static int LeadStartLimit => IntactStartIndex + (int)Math.Ceiling(RmsBound / Step);

    /// <summary>Finds every sounding segment of a channel, short ones included.</summary>
    /// <param name="samples">The decoded 48 kHz channel.</param>
    /// <returns>The segments in order.</returns>
    internal static List<Segment> Find(float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var segments = new List<Segment>();
        int onset = -1;
        int end = -1;
        for (int index = 0; index < samples.Length; index++)
        {
            if (Math.Abs(samples[index]) > Threshold)
            {
                if (onset < 0)
                {
                    onset = index;
                }

                end = index;
            }
            else if (onset >= 0 && index - end > QuietSplit)
            {
                segments.Add(Measure(samples, onset, end));
                onset = -1;
            }
        }

        if (onset >= 0)
        {
            segments.Add(Measure(samples, onset, end));
        }

        return segments;
    }

    /// <summary>
    /// Checks a recording of a lead ramp, a silent gap, an after-silence ramp and a tail ramp: exactly three sounding
    /// segments; each the full ramp within <see cref="RmsBound"/> and of full length; the lead and the after-silence ramp
    /// present from their start; the tail complete before the recording ends; and the onsets at the page's spacing within
    /// <see cref="OnsetTolerance"/>.
    /// </summary>
    /// <param name="samples">The decoded 48 kHz channel the ramps play on.</param>
    /// <param name="leadToAfterSeconds">The page's time from the lead's start to the after-silence ramp's start.</param>
    /// <param name="afterToTailSeconds">The page's time from the after-silence ramp's start to the tail's start.</param>
    /// <returns>Every failure, empty when the recording carries all three ramps.</returns>
    internal static List<string> CheckLeadGapAfterTail(float[] samples, double leadToAfterSeconds, double afterToTailSeconds)
    {
        List<Segment> segments = Find(samples);
        var failures = new List<string>();
        if (segments.Count != 3)
        {
            failures.Add(string.Create(CultureInfo.InvariantCulture, $"Expected exactly the lead, after-silence and tail ramps with silence around them; found {segments.Count} sounding segments: {string.Join("; ", segments)}."));
            return failures;
        }

        string[] names = ["lead", "after-silence", "tail"];
        for (int index = 0; index < 3; index++)
        {
            Segment segment = segments[index];
            if (!(segment.RmsError <= RmsBound))
            {
                failures.Add($"The {names[index]} ramp does not match the full ramp within RMS {RmsBound}: {segment}.");
            }

            if (segment.Length < AudioProofPage.RampSamples - LeadStartLimit || segment.Length > AudioProofPage.RampSamples + (2 * AacFrame))
            {
                failures.Add($"The {names[index]} ramp is not full length: {segment}.");
            }
        }

        for (int index = 0; index < 2; index++)
        {
            if (segments[index].StartIndex > LeadStartLimit)
            {
                failures.Add(string.Create(CultureInfo.InvariantCulture, $"The {names[index]} ramp is not present from its start: it first sounds at ramp index {segments[index].StartIndex}, beyond {LeadStartLimit}: {segments[index]}."));
            }
        }

        if (segments[2].End + AacFrame >= samples.Length)
        {
            failures.Add($"The tail ramp is not complete before the recording ends: {segments[2]} in {samples.Length} samples.");
        }

        CheckSpacing(failures, "lead", segments[0], "after-silence", segments[1], leadToAfterSeconds);
        CheckSpacing(failures, "after-silence", segments[1], "tail", segments[2], afterToTailSeconds);
        return failures;
    }

    private static void CheckSpacing(List<string> failures, string firstName, Segment first, string secondName, Segment second, double seconds)
    {
        int expected = (int)Math.Round(seconds * SampleRate);
        int actual = second.RampStart - first.RampStart;
        if (Math.Abs(actual - expected) > OnsetTolerance)
        {
            failures.Add(string.Create(CultureInfo.InvariantCulture, $"The {secondName} ramp starts {actual} samples after the {firstName} ramp; the page spaces them {expected} (±{OnsetTolerance})."));
        }
    }

    private static Segment Measure(float[] samples, int onset, int end)
    {
        float level = samples[onset];
        int startIndex = (int)Math.Round(level / Step) - 1;
        double best = double.PositiveInfinity;
        int bestLag = 0;
        for (int lag = -MaxLag; lag <= MaxLag; lag++)
        {
            int start = onset + lag - startIndex;
            if (start < 0 || start + AudioProofPage.RampSamples > samples.Length)
            {
                continue;
            }

            double sum = 0;
            int count = 0;
            for (int index = 0; index < AudioProofPage.RampSamples; index += Stride)
            {
                double error = samples[start + index] - RampAnalysis.Expected(index);
                sum += error * error;
                count++;
            }

            double rms = Math.Sqrt(sum / count);
            if (rms < best)
            {
                best = rms;
                bestLag = lag;
            }
        }

        return new Segment(onset, end, level, startIndex, best, bestLag);
    }

    /// <summary>One sounding segment and its comparison with the ideal ramp.</summary>
    /// <param name="Onset">The first sample above the threshold.</param>
    /// <param name="End">The last sample above the threshold.</param>
    /// <param name="OnsetLevel">The level at the onset.</param>
    /// <param name="StartIndex">The ramp index that level corresponds to.</param>
    /// <param name="RmsError">The RMS error against the ideal full ramp at the best lag; infinite when no full ramp fits.</param>
    /// <param name="Lag">The best lag in samples.</param>
    internal sealed record Segment(int Onset, int End, float OnsetLevel, int StartIndex, double RmsError, int Lag)
    {
        /// <summary>Gets the segment's length in samples.</summary>
        internal int Length => End - Onset + 1;

        /// <summary>Gets the sample where the best-aligned ideal ramp's index 0 lies.</summary>
        internal int RampStart => Onset + Lag - StartIndex;

        /// <inheritdoc />
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"segment at {Onset / (double)SampleRate:F3} s, {Length} samples; first level {OnsetLevel:F4} (ramp index {StartIndex}); RMS error vs full ramp {RmsError:F5} at lag {Lag:+0;-0;0}");
    }
}
