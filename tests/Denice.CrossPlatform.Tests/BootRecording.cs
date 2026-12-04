// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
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

    private const int Rate = RecordingAudioTimeline.SampleRate;

    /// <summary>
    /// Gets when the jitter started on the recording's timeline, from the start's timeline: ready reached the show when
    /// the run's timeline wrote it, counted from the first frame, which the frame clock renders at its zero. The show's own
    /// rule places the jitter from there (<see cref="BootShow.Ready"/>).
    /// </summary>
    /// <param name="timeline">The start's timeline lines, <c>startup event=&lt;name&gt; ms=&lt;elapsed&gt;</c>.</param>
    /// <param name="clock">The fixture's clock.</param>
    /// <returns>The jitter's start, in seconds of the recording.</returns>
    internal static double JitterSeconds(IReadOnlyCollection<string> timeline, TimeProvider clock)
    {
        double ready = (Moment(timeline, "ready") - Moment(timeline, "first-frame")) / 1000;
        BootShow show = BootShow.Create(static _ => { }, QuietStartup.Create(clock));
        show.Ready(ready);
        return show.JitterAt;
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
    /// <see cref="LossyRampAnalysis.Threshold"/>). Both forms of the Inviting sound pass: the full one is loudest at the
    /// jitter, the reduced one swells from 0.15 s after it.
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
