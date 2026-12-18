// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Sound and picture in sync, measured in a recording: the page flashes white and starts a <see cref="ToneHz"/> tone in
/// the same event handler, and the recording must carry the tone's start within ITU-R BT.1359's detectability limits of
/// the flash's first frame: the sound no more than <see cref="AudioLeadLimitMs"/> before the picture and no more than
/// <see cref="AudioLagLimitMs"/> after it. The page's sound is started by a first click, so the second one, the flash,
/// plays on an audio stream that is already running rather than timing the stream's opening.
/// </summary>
internal static class AvSync
{
    /// <summary>The tone's frequency: well above the boot show's sounds.</summary>
    internal const double ToneHz = 3000;

    /// <summary>How long the page plays the tone, in seconds: as long as the flash shows.</summary>
    internal const double ToneLengthSeconds = 0.3;

    /// <summary>
    /// The furthest the sound may come before the picture, in milliseconds (Tim, 2026-12-06: 65 ms on every OS). CEF holds an
    /// idle page's frame to Chromium's "No damage yet" late deadline, one 16.7 ms interval after it starts (fired 18-21 ms
    /// after it), and drops every begin-frame asked meanwhile, so an idle page's frames come about 33 ms apart; with up to
    /// one recorder slot (about 17 ms) the flash's lead spans a band about 33 ms wide. The most measured on macOS, unclamped,
    /// is 49.2 ms over 36 runs (probe runs 47637379858, 47676545952, 47676998028); ITU-R BT.1359's acceptable lead is 90 ms.
    /// Issue #195 keeps the frame-timing fix open.
    /// </summary>
    internal const double AudioLeadLimitMs = 65;

    /// <summary>The furthest the sound may come after the picture, in milliseconds (ITU-R BT.1359).</summary>
    internal const double AudioLagLimitMs = 125;

    /// <summary>The recording's audio rate.</summary>
    internal const int SampleRate = 48000;

    /// <summary>One analysis window: 160 samples (3.3 ms), exactly ten periods of the tone.</summary>
    private const int Window = 160;

    /// <summary>The weakest tone, as a sine's amplitude, the recording must carry.</summary>
    private const double LeastToneAmplitude = 0.05;

    /// <summary>A frame's mean brightness at or above which it is the white flash.</summary>
    private const double WhiteLuma = 230;

    /// <summary>
    /// Covers the page with a transparent layer whose first press starts the page's audio (a silent oscillator keeps the
    /// stream running) and whose second press turns it white and starts the tone for <see cref="ToneLengthSeconds"/>, then
    /// removes it.
    /// </summary>
    private static readonly string ArmScript = "(() => { const o = document.createElement('div'); let c = null;"
        + " o.style.cssText = 'position:fixed;left:0;top:0;width:100vw;height:100vh;z-index:2147483647;background:transparent';"
        + " o.addEventListener('pointerdown', () => { if (!c) { c = new AudioContext(); const k = c.createGain(); k.gain.value = 0;"
        + " const q = c.createOscillator(); q.connect(k).connect(c.destination); q.start(); return; }"
        + " const g = c.createGain(); g.gain.value = 0.5; const s = c.createOscillator(); s.frequency.value = " + ToneHz.ToString(CultureInfo.InvariantCulture) + "; s.connect(g).connect(c.destination);"
        + " o.style.background = '#fff'; s.start(); s.stop(c.currentTime + " + ToneLengthSeconds.ToString(CultureInfo.InvariantCulture) + ");"
        + " setTimeout(() => o.remove(), " + (ToneLengthSeconds * 1000).ToString(CultureInfo.InvariantCulture) + "); });"
        + " document.body.appendChild(o); return { x: innerWidth / 2, y: innerHeight / 2 }; })()";

    private static readonly TimeSpan Step = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    /// <summary>Gets the time the flash and tone take in the run, the pauses after each press included.</summary>
    internal static TimeSpan Duration => Pause + Pause;

    /// <summary>
    /// Flashes the page white and starts the tone in one event handler, after a first press that starts its audio. Chromium
    /// is traced through the flash, so the run's log carries the flash's frames and the flash's path through Chromium's
    /// frame pipeline (<see cref="TraceSummary.PressPath"/>).
    /// </summary>
    /// <param name="session">The page's debugging session.</param>
    /// <param name="press">Presses the left button at a page point.</param>
    /// <param name="stage">Logs a fixture stage.</param>
    /// <param name="clock">The fixture's real clock.</param>
    /// <param name="stop">Stops the waits when the run ends.</param>
    /// <returns>The flash's path through Chromium, once a pause after the flash has passed, and when its press was sent.</returns>
    internal static async Task<Flash> FlashWithToneAsync(DevToolsSession session, Func<JsonNode, string, Task> press, Action<string> stage, TimeProvider clock, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(press);
        ArgumentNullException.ThrowIfNull(stage);
        JsonNode point = JsonNode.Parse(await session.EvaluateAsync(ArmScript, Step).ConfigureAwait(false))
            ?? throw new InvalidOperationException("The sync layer could not be added.");
        await press(point, "the sync layer, starting the page's audio").ConfigureAwait(false);
        await Task.Delay(Pause, clock, stop).ConfigureAwait(false);
        long pressed = clock.GetTimestamp();
        IReadOnlyList<JsonNode>? trace = await TraceSummary.RecordAsync(
            session,
            TraceSummary.PressCategories,
            async () =>
            {
                await press(point, "the sync layer: flash and tone").ConfigureAwait(false);
                await Task.Delay(Pause, clock, stop).ConfigureAwait(false);
            },
            stage,
            clock,
            Step).ConfigureAwait(false);
        if (trace is null)
        {
            return new Flash("flash's path not traced: the run ended before the trace arrived.", pressed);
        }

        foreach (string line in TraceSummary.PressFrames(trace))
        {
            stage("flash " + line);
        }

        string path = "flash's " + TraceSummary.PressPath(trace) + ".";
        stage(path);
        return new Flash(path, pressed);
    }

    /// <summary>
    /// Checks the recording's tone starts within the limits of its flash's first frame, and logs the offset: the limits are
    /// enforced only without coverage (<see cref="CoverageRun"/>). A tone with silence inside it fails as interrupted
    /// rather than with an offset (<see cref="SyncFailure"/>). The log and a failure also give both ends of the flash and
    /// the tone, the flash's path through Chromium and the host's frame loop after its press: the tone and the flash last the same 0.3 s, so a flash whose end is in
    /// sync while its start is not had its first frames held on the way to the recording, and a flash out by as much at
    /// both ends is the whole picture shifted against the sound.
    /// </summary>
    /// <param name="decoder">The OS's recording decoder.</param>
    /// <param name="recording">The recorded MP4.</param>
    /// <param name="flashEvidence">The flash's path through Chromium (<see cref="FlashWithToneAsync"/>) and the host's frame loop after its press.</param>
    /// <param name="log">Writes the measurement.</param>
    internal static void AssertInSync(IRecordingDecoder decoder, string recording, string flashEvidence, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(log);
        ToneSpan tone = ToneSeconds(decoder.DecodeLeftChannel(recording));
        Func<double, LumaFrame> frameAt = time => decoder.DecodeFrame(recording, time);
        double flash = FlashSeconds(frameAt, tone.Start);
        double flashEnd = FlashEndSeconds(frameAt, flash);
        double offsetMs = (tone.Start - flash) * 1000;
        log(string.Create(CultureInfo.InvariantCulture, $"A/V sync: flash's first frame at {flash:F3} s, tone starts at {tone.Start:F3} s: sound {(offsetMs >= 0 ? "after" : "before")} picture by {Math.Abs(offsetMs):F1} ms; {Ends(tone, flash, flashEnd)}{(tone.Gaps.Count > 0 ? "; " + Interruption(tone) : string.Empty)}. The {flashEvidence}"));
        string? failure = SyncFailure(tone, flash, flashEnd);
        CoverageRun.RealTimeLimit(() => Assert.True(failure is null, failure + " The " + flashEvidence), log, "A/V sync");
    }

    /// <summary>
    /// Judges a measured tone against its flash: an interrupted tone (one with silence inside it) fails as "tone interrupted"
    /// with where its silence is, since a pause moves the tone's later part and says nothing of when it started; otherwise the
    /// tone's start must be within <see cref="AudioLeadLimitMs"/> before and <see cref="AudioLagLimitMs"/> after the flash's
    /// first frame.
    /// </summary>
    /// <param name="tone">The tone (<see cref="ToneSeconds"/>).</param>
    /// <param name="flash">The flash's first frame's time, in seconds (<see cref="FlashSeconds"/>).</param>
    /// <param name="flashEnd">The first frame's time after the flash, in seconds (<see cref="FlashEndSeconds"/>).</param>
    /// <returns>Why the check fails, or null when the sound and picture are in sync.</returns>
    internal static string? SyncFailure(ToneSpan tone, double flash, double flashEnd)
    {
        if (tone.Gaps.Count > 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"A/V sync not measured: {Interruption(tone)}, so the tone's later part was moved by a pause, not by sync; the tone starts at {tone.Start:F3} s and the flash's first frame is at {flash:F3} s.");
        }

        double offsetMs = (tone.Start - flash) * 1000;
        double endOffsetMs = (tone.End - flashEnd) * 1000;
        return InLimits(offsetMs)
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"Sound and picture are out of sync: the tone starts {offsetMs:F1} ms after the flash; allowed {-AudioLeadLimitMs} to {AudioLagLimitMs} ms. {Cause(offsetMs, endOffsetMs)}: {Ends(tone, flash, flashEnd)}.");
    }

    /// <summary>
    /// Names what a sync failure moved, from where the flash's start and end each fall against the tone's: with the end in
    /// the limits only the flash's first frames came late or early; with both ends out the whole picture is shifted.
    /// </summary>
    /// <param name="offsetMs">How long after the flash's first frame the tone starts, in milliseconds.</param>
    /// <param name="endOffsetMs">How long after the flash's last frame the tone ends, in milliseconds.</param>
    /// <returns>The sentence naming it.</returns>
    internal static string Cause(double offsetMs, double endOffsetMs)
    {
        if (!InLimits(endOffsetMs))
        {
            return "The flash's end is out of sync too, so the whole picture is shifted against the sound";
        }

        string when = offsetMs < 0 ? "late" : "early";
        return $"The flash's end is in sync, so its first frames reached the recording {when} while the sound did not move";
    }

    /// <summary>
    /// Finds the tone near the window where it is loudest, within twice <see cref="ToneLengthSeconds"/> either side of it, so
    /// a tone cut by a pause as long as itself is still found whole: its start is the first window there carrying at least a
    /// quarter of the loudest (its onset), its end the end of the last such window, and every run of windows between them
    /// carrying less is a gap of silence inside the tone.
    /// </summary>
    /// <param name="left">The recording's left channel at <see cref="SampleRate"/>.</param>
    /// <returns>The start, end and gaps, in seconds from the recording's start.</returns>
    internal static ToneSpan ToneSeconds(float[] left)
    {
        ArgumentNullException.ThrowIfNull(left);
        int windows = left.Length / Window;
        Assert.True(windows > 0, "The recording has no audio to find the tone in.");
        double[] amplitude = new double[windows];
        int loudest = 0;
        for (int window = 0; window < windows; window++)
        {
            amplitude[window] = ToneAmplitude(left, window * Window);
            if (amplitude[window] > amplitude[loudest])
            {
                loudest = window;
            }
        }

        Assert.True(amplitude[loudest] >= LeastToneAmplitude, string.Create(CultureInfo.InvariantCulture, $"The recording carries no {ToneHz} Hz tone: its loudest is {amplitude[loudest]:F3}."));
        double loud = amplitude[loudest] / 4;
        int reach = (int)Math.Round(2 * ToneLengthSeconds * SampleRate / Window);
        int start = Math.Max(0, loudest - reach);
        while (amplitude[start] < loud)
        {
            start++;
        }

        int end = Math.Min(windows - 1, loudest + reach);
        while (amplitude[end] < loud)
        {
            end--;
        }

        List<ToneGap> gaps = [];
        int heard = start;
        while (heard < end)
        {
            int silent = heard + 1;
            int back = silent;
            while (amplitude[back] < loud)
            {
                back++;
            }

            if (back > silent)
            {
                gaps.Add(new ToneGap(Seconds(silent), Seconds(back)));
            }

            heard = back;
        }

        return new ToneSpan(Seconds(start), Seconds(end + 1), gaps);
    }

    /// <summary>
    /// Finds the flash's first frame near <paramref name="near"/>: a white frame within 0.6 s of it, then the edge from the
    /// last frame before it that is not white, halved down to 1 ms.
    /// </summary>
    /// <param name="frameAt">Decodes the frame shown at a time of the recording, in seconds.</param>
    /// <param name="near">Where to look, in seconds: the tone's start.</param>
    /// <returns>The first white frame's time, in seconds.</returns>
    internal static double FlashSeconds(Func<double, LumaFrame> frameAt, double near)
    {
        ArgumentNullException.ThrowIfNull(frameAt);
        double? before = null;
        double? white = null;
        for (double time = Math.Max(0, near - 0.6); time <= near + 0.6; time += 0.05)
        {
            if (IsWhite(frameAt(time)))
            {
                white = time;
                break;
            }

            before = time;
        }

        Assert.True(white is not null, string.Create(CultureInfo.InvariantCulture, $"The recording shows no white flash within 0.6 s of the tone at {near:F3} s."));
        Assert.True(before is not null, string.Create(CultureInfo.InvariantCulture, $"The recording is already white 0.6 s before the tone at {near:F3} s."));
        return Edge(frameAt, before!.Value, white!.Value, whiteAfter: true);
    }

    /// <summary>
    /// Finds the flash's end: the first frame after <paramref name="flash"/> that is not white, within 1 s of it, found from
    /// the last white frame before it, halved down to 1 ms.
    /// </summary>
    /// <param name="frameAt">Decodes the frame shown at a time of the recording, in seconds.</param>
    /// <param name="flash">The flash's first white frame's time, in seconds (<see cref="FlashSeconds"/>).</param>
    /// <returns>The first frame's time after the flash, in seconds.</returns>
    internal static double FlashEndSeconds(Func<double, LumaFrame> frameAt, double flash)
    {
        ArgumentNullException.ThrowIfNull(frameAt);
        double white = flash;
        double? after = null;
        for (double time = flash + 0.05; time <= flash + 1; time += 0.05)
        {
            if (!IsWhite(frameAt(time)))
            {
                after = time;
                break;
            }

            white = time;
        }

        Assert.True(after is not null, string.Create(CultureInfo.InvariantCulture, $"The flash from {flash:F3} s does not end within 1 s."));
        return Edge(frameAt, white, after!.Value, whiteAfter: false);
    }

    /// <summary>Gives both ends of the flash and the tone, and how far the tone's end is from the flash's.</summary>
    private static string Ends(ToneSpan tone, double flash, double flashEnd) => string.Create(
        CultureInfo.InvariantCulture,
        $"the flash shows for {(flashEnd - flash) * 1000:F0} ms to {flashEnd:F3} s and the tone for {(tone.End - tone.Start) * 1000:F0} ms to {tone.End:F3} s, so the tone ends {(tone.End - flashEnd) * 1000:F1} ms after the flash");

    /// <summary>Names the tone's gaps of silence: "tone interrupted: " and where each is.</summary>
    private static string Interruption(ToneSpan tone) => "tone interrupted: " + string.Join(", ", tone.Gaps.Select(gap => string.Create(CultureInfo.InvariantCulture, $"{gap.Start * 1000:F0}–{gap.End * 1000:F0} ms ({(gap.End - gap.Start) * 1000:F0} ms of silence, {(gap.Start - tone.Start) * 1000:F0} ms after the tone's start)")));

    /// <summary>The start of an analysis window, in seconds from the recording's start.</summary>
    private static double Seconds(int window) => (double)window * Window / SampleRate;

    /// <summary>Whether a tone offset from the flash is within the limits.</summary>
    private static bool InLimits(double offsetMs) => offsetMs >= -AudioLeadLimitMs && offsetMs <= AudioLagLimitMs;

    /// <summary>
    /// Halves the interval between a time before an edge of the flash and one after it down to 1 ms, and returns the time
    /// after it.
    /// </summary>
    /// <param name="frameAt">Decodes the frame shown at a time of the recording, in seconds.</param>
    /// <param name="before">A time before the edge.</param>
    /// <param name="after">A time after the edge.</param>
    /// <param name="whiteAfter">Whether the frames after the edge are white (the flash's start) or not (its end).</param>
    /// <returns>The edge's time, in seconds, to 1 ms.</returns>
    private static double Edge(Func<double, LumaFrame> frameAt, double before, double after, bool whiteAfter)
    {
        while (after - before > 0.001)
        {
            double middle = (before + after) / 2;
            if (IsWhite(frameAt(middle)) == whiteAfter)
            {
                after = middle;
            }
            else
            {
                before = middle;
            }
        }

        return after;
    }

    /// <summary>
    /// The tone's amplitude in one window (Goertzel at <see cref="ToneHz"/> over a Hann window, so other sound barely leaks
    /// in), as a sine's peak.
    /// </summary>
    private static double ToneAmplitude(float[] samples, int offset)
    {
        double coefficient = 2 * Math.Cos(2 * Math.PI * ToneHz / SampleRate);
        double previous = 0;
        double beforePrevious = 0;
        for (int index = 0; index < Window; index++)
        {
            double hann = 0.5 * (1 - Math.Cos(2 * Math.PI * index / Window));
            double current = (samples[offset + index] * hann) + (coefficient * previous) - beforePrevious;
            beforePrevious = previous;
            previous = current;
        }

        double power = (previous * previous) + (beforePrevious * beforePrevious) - (coefficient * previous * beforePrevious);
        return 4 * Math.Sqrt(Math.Max(0, power)) / Window;
    }

    /// <summary>Whether a frame is the flash: its mean brightness over a 16 × 9 grid of points is white.</summary>
    private static bool IsWhite(LumaFrame frame)
    {
        double sum = 0;
        for (int row = 0; row < 9; row++)
        {
            for (int column = 0; column < 16; column++)
            {
                sum += frame.At(((2 * column) + 1) * frame.Width / 32, ((2 * row) + 1) * frame.Height / 18);
            }
        }

        return sum / (16 * 9) >= WhiteLuma;
    }

    /// <summary>The flash a run showed (<see cref="FlashWithToneAsync"/>).</summary>
    /// <param name="Path">The flash's path through Chromium, or why it was not traced.</param>
    /// <param name="PressedAt">When the flash's press was sent, a timestamp of the run's clock.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Flash(string Path, long PressedAt);

    /// <summary>Where the tone is in the recording.</summary>
    /// <param name="Start">The tone's start (its first loud window), in seconds from the recording's start.</param>
    /// <param name="End">The tone's end, in seconds from the recording's start.</param>
    /// <param name="Gaps">The gaps of silence between its start and end, in order.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct ToneSpan(double Start, double End, IReadOnlyList<ToneGap> Gaps);

    /// <summary>A gap of silence inside the tone.</summary>
    /// <param name="Start">The gap's start, in seconds from the recording's start.</param>
    /// <param name="End">The tone's return, in seconds from the recording's start.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct ToneGap(double Start, double End);
}
