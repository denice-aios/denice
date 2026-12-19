// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Frozen;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Finds the proof page's ramps in one mixed channel, by exact sample equality. On a float path sample i of a ramp is the
/// page's float32 value of 0.5 × (i + 1) / 19200. On Chromium's 16-bit ALSA path it is that value quantized as Chromium
/// quantizes it and read back as DENICE reads it (<see cref="PcmMath"/>), so consecutive indices may share a value and the
/// run that matches longest is taken. A run's first index says how many leading samples were not exact ramp samples; a
/// media element's leading samples are then compared with a reference lead-in, sample by sample.
/// </summary>
internal static class RampAnalysis
{
    /// <summary>The leading samples Chromium's media-element path fades in (5 ms at 48 kHz).</summary>
    internal const int MediaLeadFrames = 240;

    private const int MinimumRun = 64;
    private static readonly float[] FloatRamp = Build(index => (float)(0.5 * (index + 1) / AudioProofPage.RampSamples));
    private static readonly float[] S16Ramp = Build(index => PcmMath.S16ToFloat(PcmMath.ChromiumFloatToS16(FloatRamp[index])));
    private static readonly FrozenDictionary<float, int[]> FloatIndex = IndexOf(FloatRamp);
    private static readonly FrozenDictionary<float, int[]> S16Index = IndexOf(S16Ramp);

    /// <summary>Which ramp samples a path delivers.</summary>
    internal enum Precision
    {
        /// <summary>The page's float32 samples, unchanged.</summary>
        Float,

        /// <summary>Chromium's 16-bit quantization, read back by DENICE.</summary>
        Signed16,
    }

    /// <summary>Gets one expected ramp sample.</summary>
    /// <param name="index">The ramp index.</param>
    /// <param name="precision">The path's precision.</param>
    /// <returns>The exact sample.</returns>
    internal static float Expected(int index, Precision precision = Precision.Float) => (precision == Precision.Float ? FloatRamp : S16Ramp)[index];

    /// <summary>Finds every ramp run of at least 64 exact samples in a channel.</summary>
    /// <param name="samples">The mixed channel.</param>
    /// <param name="precision">The path's precision.</param>
    /// <returns>The runs in order.</returns>
    internal static IReadOnlyList<Run> Find(float[] samples, Precision precision = Precision.Float)
    {
        ArgumentNullException.ThrowIfNull(samples);
        float[] ramp = precision == Precision.Float ? FloatRamp : S16Ramp;
        FrozenDictionary<float, int[]> index = precision == Precision.Float ? FloatIndex : S16Index;
        var runs = new List<Run>();
        int position = 0;
        while (position < samples.Length)
        {
            Run best = Longest(samples, position, ramp, index);
            if (best.Length >= MinimumRun)
            {
                runs.Add(best);
                position += best.Length;
            }
            else
            {
                position++;
            }
        }

        return runs;
    }

    /// <summary>
    /// Chromium's media-element fade-in applied to the ramp's first <see cref="MediaLeadFrames"/> samples, with Chromium's
    /// own float arithmetic: blink audio_renderer_mixer_input.cc ProvideInput multiplies sample i by
    /// <c>static_cast&lt;float&gt;(start_volume + i) * fade_in_step</c>, where fade_in_step is 1/240 for the 5 ms
    /// (kFadeInDuration) at 48 kHz. A path that converts to 16 bits does so after the fade.
    /// </summary>
    /// <param name="precision">The path's precision.</param>
    /// <returns>The expected faded samples for ramp indices 0 to 239.</returns>
    internal static float[] FadeModel(Precision precision = Precision.Float)
    {
        const float step = 1f / MediaLeadFrames;
        float[] faded = new float[MediaLeadFrames];
        for (int index = 0; index < faded.Length; index++)
        {
            float value = FloatRamp[index] * (index * step);
            faded[index] = precision == Precision.Float ? value : PcmMath.S16ToFloat(PcmMath.ChromiumFloatToS16(value));
        }

        return faded;
    }

    /// <summary>Gets the samples that precede a run in place of its missing leading indices.</summary>
    /// <param name="samples">The mixed channel.</param>
    /// <param name="run">A run that starts after index 0.</param>
    /// <returns>The run's first index of samples ending where the run starts, or empty when the channel starts too late.</returns>
    internal static float[] LeadIn(float[] samples, Run run)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return run.FirstIndex > 0 && run.Position >= run.FirstIndex ? samples[(run.Position - run.FirstIndex)..run.Position] : [];
    }

    /// <summary>Takes a reference lead-in from a capture: the samples before the first run that starts at the given index.</summary>
    /// <param name="samples">The reference channel, such as the unredirected baseline's sink capture.</param>
    /// <param name="leadFrames">The run's first index.</param>
    /// <returns>The reference lead-in, or empty when the capture has no such run.</returns>
    internal static float[] ReferenceLeadIn(float[] samples, int leadFrames)
    {
        Run? run = Find(samples).Cast<Run?>().FirstOrDefault(candidate => candidate!.Value.FirstIndex == leadFrames && candidate.Value.Position >= leadFrames);
        return run is { } found ? LeadIn(samples, found) : [];
    }

    /// <summary>
    /// Judges a ramp that starts after index 0 against a reference lead-in: every leading sample must be present and equal to
    /// the reference sample at the same position, in order, directly followed by exact ramp samples from the run's first
    /// index to the ramp's end. Every one of the element's samples is counted as matched or mismatched; the samples after
    /// the lead-in are compared with the exact ramp, which a complete reference holds (<see cref="CheckReference"/>).
    /// </summary>
    /// <param name="samples">The mixed channel.</param>
    /// <param name="run">The run.</param>
    /// <param name="reference">The reference lead-in.</param>
    /// <param name="precision">The path's precision.</param>
    /// <returns>The verdict.</returns>
    internal static LeadInVerdict CompareLeadIn(float[] samples, Run run, ReadOnlySpan<float> reference, Precision precision = Precision.Float)
    {
        ArgumentNullException.ThrowIfNull(samples);
        float[] lead = LeadIn(samples, run);
        if (reference.Length == 0 || run.FirstIndex != reference.Length || lead.Length != reference.Length)
        {
            return new LeadInVerdict(false, 0, 0, 0, 0, $"lead-in of {lead.Length} samples against a reference of {reference.Length}");
        }

        int matched = run.Length;
        int firstMismatch = -1;
        for (int index = 0; index < lead.Length; index++)
        {
            if (Same(lead[index], reference[index]))
            {
                matched++;
            }
            else if (firstMismatch < 0)
            {
                firstMismatch = index;
            }
        }

        // After the exact run: the element's remaining samples, missing ones counted as mismatched.
        int rampEnd = run.FirstIndex + run.Length;
        for (int index = rampEnd; index < AudioProofPage.RampSamples; index++)
        {
            int position = run.Position + index - run.FirstIndex;
            if (position < samples.Length && Same(samples[position], Expected(index, precision)))
            {
                matched++;
            }
            else if (firstMismatch < 0)
            {
                firstMismatch = index;
            }
        }

        int mismatched = AudioProofPage.RampSamples - matched;
        string detail = "every leading sample equals the reference";
        if (rampEnd != AudioProofPage.RampSamples)
        {
            detail = $"exact ramp ends at index {rampEnd}, not {AudioProofPage.RampSamples}";
        }
        else if (firstMismatch >= 0)
        {
            detail = $"lead-in sample {firstMismatch} is {lead[firstMismatch]:R}, reference {reference[firstMismatch]:R}";
        }

        return new LeadInVerdict(rampEnd == AudioProofPage.RampSamples && mismatched == 0, lead.Length, matched, mismatched, firstMismatch, detail);
    }

    /// <summary>
    /// Judges whether a reference capture holds the media element from its first output sample: it must contain a run
    /// starting at ramp index <paramref name="leadFrames"/> that is exact to the ramp's end; at least one captured sample
    /// must precede the element's first sample (the capture started before the element played); every lead-in sample after
    /// the first must be non-zero (a fade, not padding where capture had not started); and every captured sample before the
    /// element must be silence or part of an earlier exact ramp (the other streams play only on the other channel).
    /// </summary>
    /// <param name="samples">The reference channel.</param>
    /// <param name="leadFrames">The faded leading samples.</param>
    /// <returns>The verdict.</returns>
    internal static ReferenceCheck CheckReference(float[] samples, int leadFrames)
    {
        ArgumentNullException.ThrowIfNull(samples);
        IReadOnlyList<Run> runs = Find(samples);
        int media = -1;
        for (int index = 0; index < runs.Count && media < 0; index++)
        {
            media = runs[index].FirstIndex == leadFrames ? index : -1;
        }

        if (media < 0)
        {
            return new ReferenceCheck(false, -1, $"no exact ramp run starts at ramp index {leadFrames}");
        }

        Run run = runs[media];
        int start = run.Position - leadFrames;
        if (run.FirstIndex + run.Length != AudioProofPage.RampSamples)
        {
            return new ReferenceCheck(false, start, $"the reference's exact ramp ends at index {run.FirstIndex + run.Length}, not {AudioProofPage.RampSamples}");
        }

        if (start < 1)
        {
            return new ReferenceCheck(false, start, start == 0 ? "capture begins at the element's first sample: no captured sample precedes it" : $"capture begins {-start} samples into the element");
        }

        for (int index = 1; index < leadFrames; index++)
        {
            if (BitConverter.SingleToInt32Bits(samples[start + index]) == 0)
            {
                return new ReferenceCheck(false, start, $"lead-in sample {index} is zero: padding, not the fade");
            }
        }

        int earlier = 0;
        for (int position = 0; position < start; position++)
        {
            while (earlier < media && runs[earlier].Position + runs[earlier].Length <= position)
            {
                earlier++;
            }

            bool inEarlierRamp = earlier < media && position >= runs[earlier].Position;
            if (!inEarlierRamp && BitConverter.SingleToInt32Bits(samples[position]) != 0)
            {
                return new ReferenceCheck(false, start, $"captured sample {position}, before the element's first sample at {start}, is {samples[position]:R}, not silence or an earlier ramp");
            }
        }

        return new ReferenceCheck(true, start, $"{start} captured samples precede the element's first sample, then its {leadFrames}-sample lead-in and the exact ramp to index {AudioProofPage.RampSamples}");
    }

    private static Run Longest(float[] samples, int position, float[] ramp, FrozenDictionary<float, int[]> index)
    {
        var best = new Run(position, 0, 0);
        if (BitConverter.SingleToInt32Bits(samples[position]) == 0 || !index.TryGetValue(samples[position], out int[]? candidates))
        {
            return best;
        }

        foreach (int first in candidates)
        {
            int length = 0;
            while (position + length < samples.Length && first + length < ramp.Length && Same(samples[position + length], ramp[first + length]))
            {
                length++;
            }

            if (length > best.Length)
            {
                best = new Run(position, first, length);
            }
        }

        return best;
    }

    // Exact sample equality, bit for bit: the analysis accepts no tolerance.
    private static bool Same(float first, float second) => BitConverter.SingleToInt32Bits(first) == BitConverter.SingleToInt32Bits(second);

    private static float[] Build(Func<int, float> sample) => [.. Enumerable.Range(0, AudioProofPage.RampSamples).Select(sample)];

    private static FrozenDictionary<float, int[]> IndexOf(float[] ramp) =>
        Enumerable.Range(0, ramp.Length).GroupBy(index => ramp[index]).ToFrozenDictionary(group => group.Key, group => group.ToArray());

    /// <summary>One run of exact ramp samples in the mix.</summary>
    /// <param name="Position">Its first sample's position in the channel.</param>
    /// <param name="FirstIndex">The ramp index of its first sample (0 when nothing leading differs).</param>
    /// <param name="Length">The contiguous exact samples.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Run(int Position, int FirstIndex, int Length)
    {
        /// <summary>Gets a value indicating whether the run is one whole ramp from index 0.</summary>
        internal bool Complete => FirstIndex == 0 && Length == AudioProofPage.RampSamples;
    }

    /// <summary>The verdict on a ramp's leading samples against a reference.</summary>
    /// <param name="Accepted">Whether every leading sample is present, equal to the reference and followed by the exact ramp.</param>
    /// <param name="Compared">The leading samples compared.</param>
    /// <param name="Matched">The element's samples (of 19200) equal to the reference.</param>
    /// <param name="Mismatched">The element's samples that differ or are missing.</param>
    /// <param name="FirstMismatch">The element index of the first sample that differs, or -1.</param>
    /// <param name="Detail">Why.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct LeadInVerdict(bool Accepted, int Compared, int Matched, int Mismatched, int FirstMismatch, string Detail);

    /// <summary>Whether a reference capture holds the media element from its first output sample.</summary>
    /// <param name="Complete">Whether it does.</param>
    /// <param name="Start">The capture position of the element's first sample, or -1 when no element run was found.</param>
    /// <param name="Detail">Why.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct ReferenceCheck(bool Complete, int Start, string Detail);
}
