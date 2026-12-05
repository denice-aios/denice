// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Reads the stub engine's speech back out of the drained mix. Nothing else sounds in the proof's mix and every stub tone
/// sample is non-zero, so the mix's non-zero samples, in order, are the tone samples of the utterances in speak order:
/// each utterance before the last is matched in full, and the last takes the rest. Each matched tone sample gets the host
/// time at which it was mixed (its packet's time plus its position in the packet), which times every start, word and end
/// sample exactly, and an utterance's mixed frames run to its last matched tone sample.
/// </summary>
internal sealed class StubMix
{
    private readonly long[][] _toneTimes;

    private StubMix(IReadOnlyList<StubSpeechPlan> plans, long[][] toneTimes, int matched, int inMix, bool identical, StubMismatch? firstMismatch)
    {
        Plans = plans;
        _toneTimes = toneTimes;
        Matched = matched;
        InMix = inMix;
        Identical = identical;
        FirstMismatch = firstMismatch;
    }

    /// <summary>Gets the plans in speak order.</summary>
    internal IReadOnlyList<StubSpeechPlan> Plans { get; }

    /// <summary>Gets the tone samples matched to the plans.</summary>
    internal int Matched { get; }

    /// <summary>Gets the non-zero samples in the mix.</summary>
    internal int InMix { get; }

    /// <summary>Gets a value indicating whether the mix's non-zero samples are exactly the plans' tone, prefix by prefix.</summary>
    internal bool Identical { get; }

    /// <summary>Gets the first mixed sample that is not its plan's tone sample, or null when every matched sample is.</summary>
    internal StubMismatch? FirstMismatch { get; }

    /// <summary>Matches the mix against the plans.</summary>
    /// <param name="plans">The plans in speak order.</param>
    /// <param name="packets">The drained left-channel packets.</param>
    /// <param name="packetTimes">Each packet's host time in milliseconds.</param>
    /// <returns>The match.</returns>
    internal static StubMix Analyze(IReadOnlyList<StubSpeechPlan> plans, IReadOnlyList<float[]> packets, IReadOnlyList<long> packetTimes)
    {
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(packets);
        ArgumentNullException.ThrowIfNull(packetTimes);
        var mixed = new List<(float Sample, long Nanoseconds)>();
        for (int packet = 0; packet < packets.Count; packet++)
        {
            float[] samples = packets[packet];
            for (int frame = 0; frame < samples.Length; frame++)
            {
                if (samples[frame] != 0f)
                {
                    mixed.Add((samples[frame], (packetTimes[packet] * 1_000_000) + (frame * 1_000_000_000L / MixerCore.SampleRate)));
                }
            }
        }

        bool identical = true;
        StubMismatch? first = null;
        int next = 0;
        long[][] times = new long[plans.Count][];
        for (int index = 0; index < plans.Count; index++)
        {
            float[] plan = plans[index].Samples;
            times[index] = Enumerable.Repeat(-1L, plan.Length).ToArray();
            for (int frame = 0; frame < plan.Length && next < mixed.Count; frame++)
            {
                if (plan[frame] == 0f)
                {
                    continue;
                }

                if (!mixed[next].Sample.Equals(plan[frame]))
                {
                    identical = false;
                    first ??= new StubMismatch(index, frame, next, plan[frame], mixed[next].Sample, mixed[next].Nanoseconds / 1e6);
                }

                times[index][frame] = mixed[next].Nanoseconds;
                next++;
            }
        }

        identical &= next == mixed.Count;
        return new StubMix(plans, times, next, mixed.Count, identical, first);
    }

    /// <summary>Gets the plan frames of an utterance that reached the mix: up to and including its last mixed tone frame.</summary>
    /// <param name="utterance">The utterance's index in speak order.</param>
    /// <returns>The frames.</returns>
    internal int FramesMixed(int utterance)
    {
        long[] times = _toneTimes[utterance];
        StubSpeechPlan plan = Plans[utterance];
        int last = Array.FindLastIndex(times, time => time >= 0);
        int lastTone = Array.FindLastIndex(plan.Samples, sample => sample != 0f);
        if (last < 0)
        {
            return 0;
        }

        return last == lastTone ? plan.Samples.Length : last + 1;
    }

    /// <summary>Gets the host time in milliseconds at which a plan frame was mixed, or null for a silent or unmixed frame.</summary>
    /// <param name="utterance">The utterance's index in speak order.</param>
    /// <param name="frame">The plan frame.</param>
    /// <returns>Host milliseconds, or null.</returns>
    internal double? FrameMixedMilliseconds(int utterance, int frame)
    {
        long time = _toneTimes[utterance][frame];
        return time < 0 ? null : time / 1e6;
    }

    /// <summary>Gets the host time in milliseconds at which a plan event's sample was mixed, or null if it was not.</summary>
    /// <param name="utterance">The utterance's index in speak order.</param>
    /// <param name="index">The event's index in its plan.</param>
    /// <returns>Host milliseconds, or null.</returns>
    internal double? EventMixedMilliseconds(int utterance, int index) => FrameMixedMilliseconds(utterance, Plans[utterance].Events[index].Frame);
}
