// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// One stretch of tone in a decoded recording channel: where it starts and ends and its pitch. The desktop recording
/// fixtures find a page's tones in their decoded AAC track with it: a 10 ms window is sound when its RMS is above
/// <see cref="SoundRms"/>, sound windows less than <see cref="BridgedGap"/> apart are one tone, and the pitch is the whole
/// cycles between the tone's first and last rising zero crossings over the time between them.
/// </summary>
/// <param name="StartSeconds">The tone's first sound window.</param>
/// <param name="EndSeconds">The end of the tone's last sound window.</param>
/// <param name="Hertz">The tone's pitch.</param>
internal sealed record ToneSegment(double StartSeconds, double EndSeconds, double Hertz)
{
    /// <summary>The RMS above which a window is sound; a page tone at gain 0.25 has about 0.18, AAC's silence far less.</summary>
    internal const double SoundRms = 0.02;

    /// <summary>The shortest stretch of sound that is a tone.</summary>
    internal static readonly TimeSpan ShortestTone = TimeSpan.FromMilliseconds(100);

    /// <summary>The longest quiet stretch inside one tone.</summary>
    internal static readonly TimeSpan BridgedGap = TimeSpan.FromMilliseconds(30);

    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(10);

    /// <summary>Gets the tone's length.</summary>
    internal double Seconds => EndSeconds - StartSeconds;

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Hertz:F0} Hz from {StartSeconds:F2} s for {Seconds:F2} s");

    /// <summary>Finds the tones of a channel, in order.</summary>
    /// <param name="samples">The channel's samples.</param>
    /// <param name="sampleRate">The samples per second.</param>
    /// <returns>The tones.</returns>
    internal static IReadOnlyList<ToneSegment> Find(float[] samples, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        int window = (int)(sampleRate * Window.TotalSeconds);
        int bridged = (int)(BridgedGap.TotalSeconds / Window.TotalSeconds);
        var tones = new List<ToneSegment>();
        int start = -1;
        int lastSound = -1;
        int windows = samples.Length / window;
        for (int index = 0; index <= windows; index++)
        {
            bool sound = index < windows && Rms(samples.AsSpan(index * window, window)) > SoundRms;
            if (sound)
            {
                start = start < 0 ? index : start;
                lastSound = index;
                continue;
            }

            if (start >= 0 && (index == windows || index - lastSound > bridged))
            {
                AddTone(tones, samples, sampleRate, start * window, (lastSound + 1) * window);
                start = -1;
            }
        }

        return tones;
    }

    /// <summary>
    /// Finds the sample-to-sample jumps inside the tone that its own sine cannot make: a step larger than twice the steepest
    /// slope of a sine at the nominal pitch and the tone's peak amplitude is a splice, click or dropout.
    /// </summary>
    /// <param name="samples">The channel the tone was found in.</param>
    /// <param name="sampleRate">The samples per second.</param>
    /// <param name="nominalHertz">The pitch the tone was played at.</param>
    /// <returns>Each jump's time from the tone's start, in seconds.</returns>
    internal IReadOnlyList<double> Discontinuities(float[] samples, int sampleRate, double nominalHertz)
    {
        ArgumentNullException.ThrowIfNull(samples);
        int first = (int)(StartSeconds * sampleRate);
        int end = Math.Min(samples.Length, (int)(EndSeconds * sampleRate));
        double peak = 0;
        for (int index = first; index < end; index++)
        {
            peak = Math.Max(peak, Math.Abs(samples[index]));
        }

        double limit = 2 * (2 * Math.PI * nominalHertz / sampleRate) * peak;
        var jumps = new List<double>();
        for (int index = first + 1; index < end; index++)
        {
            if (Math.Abs(samples[index] - samples[index - 1]) > limit)
            {
                jumps.Add((index - first) / (double)sampleRate);
            }
        }

        return jumps;
    }

    private static void AddTone(List<ToneSegment> tones, float[] samples, int sampleRate, int first, int end)
    {
        double seconds = (end - first) / (double)sampleRate;
        if (seconds < ShortestTone.TotalSeconds)
        {
            return;
        }

        int rising = 0;
        int firstRising = -1;
        int lastRising = -1;
        for (int index = first + 1; index < end; index++)
        {
            if (samples[index - 1] < 0 && samples[index] >= 0)
            {
                rising++;
                firstRising = firstRising < 0 ? index : firstRising;
                lastRising = index;
            }
        }

        double hertz = rising > 1 ? (rising - 1) * (double)sampleRate / (lastRising - firstRising) : 0;
        tones.Add(new ToneSegment(first / (double)sampleRate, end / (double)sampleRate, hertz));
    }

    private static double Rms(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (float sample in samples)
        {
            sum += sample * (double)sample;
        }

        return Math.Sqrt(sum / samples.Length);
    }
}
