// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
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
    /// stream running) and whose second press turns it white and starts the tone for 0.3 s, then removes it.
    /// </summary>
    private const string ArmScript = "(() => { const o = document.createElement('div'); let c = null;"
        + " o.style.cssText = 'position:fixed;left:0;top:0;width:100vw;height:100vh;z-index:2147483647;background:transparent';"
        + " o.addEventListener('pointerdown', () => { if (!c) { c = new AudioContext(); const k = c.createGain(); k.gain.value = 0;"
        + " const q = c.createOscillator(); q.connect(k).connect(c.destination); q.start(); return; }"
        + " const g = c.createGain(); g.gain.value = 0.5; const s = c.createOscillator(); s.frequency.value = 3000; s.connect(g).connect(c.destination);"
        + " o.style.background = '#fff'; s.start(); s.stop(c.currentTime + 0.3); setTimeout(() => o.remove(), 300); });"
        + " document.body.appendChild(o); return { x: innerWidth / 2, y: innerHeight / 2 }; })()";

    private static readonly TimeSpan Step = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    /// <summary>Gets the time the flash and tone take in the run, the pauses after each press included.</summary>
    internal static TimeSpan Duration => Pause + Pause;

    /// <summary>Flashes the page white and starts the tone in one event handler, after a first press that starts its audio.</summary>
    /// <param name="session">The page's debugging session.</param>
    /// <param name="press">Presses the left button at a page point.</param>
    /// <param name="clock">The fixture's real clock.</param>
    /// <param name="stop">Stops the waits when the run ends.</param>
    /// <returns>A task that completes a pause after the flash.</returns>
    internal static async Task FlashWithToneAsync(DevToolsSession session, Func<JsonNode, string, Task> press, TimeProvider clock, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(press);
        JsonNode point = JsonNode.Parse(await session.EvaluateAsync(ArmScript, Step).ConfigureAwait(false))
            ?? throw new InvalidOperationException("The sync layer could not be added.");
        await press(point, "the sync layer, starting the page's audio").ConfigureAwait(false);
        await Task.Delay(Pause, clock, stop).ConfigureAwait(false);
        await press(point, "the sync layer: flash and tone").ConfigureAwait(false);
        await Task.Delay(Pause, clock, stop).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks the recording's tone starts within the limits of its flash's first frame, and logs the offset: the limits are
    /// enforced only without coverage (<see cref="CoverageRun"/>).
    /// </summary>
    /// <param name="decoder">The OS's recording decoder.</param>
    /// <param name="recording">The recorded MP4.</param>
    /// <param name="log">Writes the measurement.</param>
    internal static void AssertInSync(IRecordingDecoder decoder, string recording, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(log);
        double tone = ToneOnsetSeconds(decoder.DecodeLeftChannel(recording));
        double flash = FlashSeconds(time => decoder.DecodeFrame(recording, time), tone);
        double offsetMs = (tone - flash) * 1000;
        log(string.Create(CultureInfo.InvariantCulture, $"A/V sync: flash's first frame at {flash:F3} s, tone starts at {tone:F3} s: sound {(offsetMs >= 0 ? "after" : "before")} picture by {Math.Abs(offsetMs):F1} ms"));
        CoverageRun.RealTimeLimit(
            () => Assert.True(
                offsetMs >= -AudioLeadLimitMs && offsetMs <= AudioLagLimitMs,
                string.Create(CultureInfo.InvariantCulture, $"Sound and picture are out of sync: the tone starts {offsetMs:F1} ms after the flash; allowed {-AudioLeadLimitMs} to {AudioLagLimitMs} ms.")),
            log,
            "A/V sync");
    }

    /// <summary>
    /// Finds the tone's start: the window where the tone is loudest, then back through every window still carrying at least a
    /// quarter of that, to the first.
    /// </summary>
    /// <param name="left">The recording's left channel at <see cref="SampleRate"/>.</param>
    /// <returns>The start, in seconds from the recording's start.</returns>
    internal static double ToneOnsetSeconds(float[] left)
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
        int start = loudest;
        while (start > 0 && amplitude[start - 1] >= amplitude[loudest] / 4)
        {
            start--;
        }

        return (double)start * Window / SampleRate;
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
        double low = before!.Value;
        double high = white!.Value;
        while (high - low > 0.001)
        {
            double middle = (low + high) / 2;
            if (IsWhite(frameAt(middle)))
            {
                high = middle;
            }
            else
            {
                low = middle;
            }
        }

        return high;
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
}
