// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text.RegularExpressions;
using Denice.Desktop.Audio;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The boot show as a run's recording carries it, checked on every OS's screen fixture through that OS's decoder: during
/// the mark beat the recorded video shows the orb, not the plain background, and the recorded audio is not silent around
/// the jitter and through the opening. The run's frame clock is the recording's timeline, so the show's times are the
/// recording's. The first frame may be dark: the tight orb fades in, so the frame is sampled inside the mark beat.
/// </summary>
internal static class BootRecording
{
    /// <summary>
    /// The time the mark beat's frame is sampled at: inside 0.6–2.0 s, after the core has become the mark (1.15 s) and
    /// before the jitter's earliest start.
    /// </summary>
    internal const double MarkSampleSeconds = BootShow.JitterFrom - 0.5;

    /// <summary>The brightness difference from the orb slot's plain level that counts as something drawn.</summary>
    private const int DrawnDifference = 32;

    /// <summary>The share of the orb slot's pixels that must be drawn for the mark to be shown.</summary>
    private const double ShownShare = 0.01;

    /// <summary>The sound a beat's stretch of the recording must carry for it not to be silent.</summary>
    private const double HeardSeconds = 0.1;

    private const int Rate = IAudioTrackInput.SampleRate;

    /// <summary>The slack for the start's timeline, which counts whole milliseconds.</summary>
    private const double TimelineSlack = 0.002;

    /// <summary>Half a millisecond: how far the statistics' times, written to the millisecond, may lie from the run's own.</summary>
    private const double RoundedSlack = 0.0005;

    /// <summary>
    /// Gets the earliest time ready can have reached the show on the recording's timeline, from the start's timeline: its
    /// ready counted from its first frame. The run writes first-frame once the frames thread has presented, captured and
    /// handed back the first frame, which takes a varying time after the frame clock's zero (0.1 to 0.75 s on the hosted Mac
    /// runners), so the show's ready on the frame clock is never earlier than this, and may be later.
    /// </summary>
    /// <param name="timeline">The start's timeline lines, <c>startup event=&lt;name&gt; ms=&lt;elapsed&gt;</c>.</param>
    /// <returns>The earliest ready, in seconds of the recording.</returns>
    internal static double EarliestReadySeconds(IReadOnlyCollection<string> timeline) =>
        (Moment(timeline, "ready") - Moment(timeline, "first-frame")) / 1000;

    /// <summary>
    /// Gets when the jitter started on the recording's timeline, as the run's frames planned it when ready reached the show
    /// (the statistics' boot show sentence, on the frame clock the recording follows). Checks ready reached the show no
    /// earlier than the start's timeline allows, and the jitter lies where the show's own rule puts it after that ready
    /// (<see cref="BootShow.Ready"/>), within the statistics' rounding.
    /// </summary>
    /// <param name="statistics">The desktop's last frame statistics.</param>
    /// <param name="earliestReady">The earliest ready the start's timeline allows (<see cref="EarliestReadySeconds"/>).</param>
    /// <param name="log">Writes the evidence.</param>
    /// <returns>The jitter's start, in seconds of the recording.</returns>
    internal static double JitterSeconds(string statistics, double earliestReady, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(log);
        Match show = Regex.Match(statistics, @"Boot show: ready at (?<ready>[0-9.]+) s, jitter at (?<jitter>[0-9.]+) s of the frame clock\.", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout);
        Assert.True(show.Success, "The run's statistics do not say when ready reached the boot show: " + statistics);
        double ready = double.Parse(show.Groups["ready"].Value, CultureInfo.InvariantCulture);
        double jitter = double.Parse(show.Groups["jitter"].Value, CultureInfo.InvariantCulture);
        log(string.Create(CultureInfo.InvariantCulture, $"Boot show ready at {ready:F3} s of the frame clock (the start's timeline allows {earliestReady:F3} s at the earliest); jitter at {jitter:F3} s."));
        Assert.True(ready >= earliestReady - TimelineSlack, string.Create(CultureInfo.InvariantCulture, $"Ready reached the boot show at {ready:F3} s of the frame clock, before the start's timeline wrote it ({earliestReady:F3} s after its first frame)."));

        // The show's rule (BootShow.Ready): the jitter leaves the sound its lead after ready, falls on a shared keyframe, and
        // is reached by the mark's loops, each of which may run up to LoopStepsMax steps, so it lies no later than one
        // longest loop and one shared keyframe beyond the lead. The loops' lengths come from the show's walk, so the exact
        // keyframe is the run's, not one a fresh show can repeat.
        double shared = OrbGraph.SharedEvery * OrbGraph.KeySeconds;
        double earliest = ready + HostSound.Inviting.LeadSeconds - TimelineSlack;
        double latest = ready + HostSound.Inviting.LeadSeconds + ((BootShow.LoopStepsMax * OrbGraph.KeySeconds) + shared) + RoundedSlack;
        double offShared = Math.Abs(jitter - (Math.Round(jitter / shared) * shared));
        Assert.True(jitter >= earliest && jitter <= latest && offShared <= RoundedSlack, string.Create(CultureInfo.InvariantCulture, $"The jitter at {jitter:F3} s is not a shared keyframe that leaves the sound its {HostSound.Inviting.LeadSeconds:F2} s lead after ready at {ready:F3} s within one loop ({earliest:F3} s to {latest:F3} s)."));
        return jitter;
    }

    /// <summary>
    /// Checks the recording shows the orb during the mark beat: in the frame at <see cref="MarkSampleSeconds"/>, at least
    /// <see cref="ShownShare"/> of the None layout's orb slot differs from the slot's plain level, its most common
    /// brightness, by more than <see cref="DrawnDifference"/>.
    /// </summary>
    /// <param name="decoder">The OS's decoder.</param>
    /// <param name="recording">The run's MP4.</param>
    /// <param name="window">The window's content size in points, as the screen laid it out.</param>
    /// <param name="log">Writes the evidence.</param>
    internal static void AssertMarkShown(IRecordingDecoder decoder, string recording, SKSizeI window, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(log);
        LumaFrame frame = decoder.DecodeFrame(recording, MarkSampleSeconds);
        SKRect points = LayoutNumbers.Screen.NoneOrbSlot(window) ?? throw new InvalidOperationException("The window has no None orb slot: " + window);
        double scale = frame.Width / (double)window.Width;
        SKRectI slot = SKRectI.Intersect(SKRectI.Round(new SKRect((float)(points.Left * scale), (float)(points.Top * scale), (float)(points.Right * scale), (float)(points.Bottom * scale))), SKRectI.Create(frame.Width, frame.Height));
        Assert.False(slot.IsEmpty, "The orb slot lies outside the recorded frame: " + slot);
        int[] levels = new int[256];
        for (int y = slot.Top; y < slot.Bottom; y++)
        {
            for (int x = slot.Left; x < slot.Right; x++)
            {
                levels[frame.At(x, y)]++;
            }
        }

        int plain = Array.IndexOf(levels, levels.Max());
        int drawn = levels.Where((count, level) => Math.Abs(level - plain) > DrawnDifference).Sum();
        int pixels = slot.Width * slot.Height;
        log(string.Create(CultureInfo.InvariantCulture, $"Mark beat frame at {MarkSampleSeconds:F2} s ({frame.Width}x{frame.Height}): {drawn} of the orb slot's {pixels} pixels {slot} differ from its plain level {plain} by more than {DrawnDifference}."));
        Assert.True(drawn >= pixels * ShownShare, string.Create(CultureInfo.InvariantCulture, $"The recording shows the plain background in the orb slot during the mark beat: {drawn} of {pixels} pixels drawn at {MarkSampleSeconds:F2} s."));
    }

    /// <summary>
    /// Checks the recording is not silent around the jitter, from its sound's lead to the opening, and through the opening,
    /// to idle: each stretch carries at least <see cref="HeardSeconds"/> of sound (<see cref="LossyRampAnalysis.Find"/>, above
    /// <see cref="LossyRampAnalysis.Threshold"/>). The Inviting sound is loudest at the jitter.
    /// </summary>
    /// <param name="decoder">The OS's decoder.</param>
    /// <param name="recording">The run's MP4.</param>
    /// <param name="jitter">When the jitter started, in seconds of the recording (<see cref="JitterSeconds"/>).</param>
    /// <param name="log">Writes the evidence.</param>
    internal static void AssertSoundAtJitterAndOpen(IRecordingDecoder decoder, string recording, double jitter, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(log);
        List<LossyRampAnalysis.Segment> sounds = LossyRampAnalysis.Find(decoder.DecodeLeftChannel(recording));
        log(string.Create(CultureInfo.InvariantCulture, $"Jitter at {jitter:F3} s; recorded sound: {string.Join(", ", sounds.Select(sound => string.Create(CultureInfo.InvariantCulture, $"{sound.Onset / (double)Rate:F3} s for {sound.Length / (double)Rate:F3} s")))}"));
        double open = jitter + (BootShow.OpenFrom - BootShow.JitterFrom);
        double idle = jitter + (BootShow.IdleFrom - BootShow.JitterFrom);
        AssertHeard(sounds, jitter - HostSound.Inviting.LeadSeconds, open, "the jitter");
        AssertHeard(sounds, open, idle, "the opening");
    }

    private static void AssertHeard(List<LossyRampAnalysis.Segment> sounds, double from, double to, string beat)
    {
        int first = (int)(from * Rate);
        int end = (int)(to * Rate);
        int heard = sounds.Sum(sound => Math.Max(0, Math.Min(sound.End + 1, end) - Math.Max(sound.Onset, first)));
        Assert.True(heard >= HeardSeconds * Rate, string.Create(CultureInfo.InvariantCulture, $"The recording is silent around {beat}: {heard / (double)Rate:F3} s of sound from {from:F3} s to {to:F3} s."));
    }

    private static double Moment(IReadOnlyCollection<string> timeline, string name)
    {
        string prefix = "startup event=" + name + " ms=";
        string line = Assert.Single(timeline, written => written.StartsWith(prefix, StringComparison.Ordinal));
        return double.Parse(line.AsSpan(prefix.Length), CultureInfo.InvariantCulture);
    }
}
