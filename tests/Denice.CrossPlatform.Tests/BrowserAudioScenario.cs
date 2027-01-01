// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The OS-neutral steps of the real-CEF browser-audio fixtures, run on a fixture child's main thread: pump the browser
/// (with whatever the OS's main thread must also run) until a condition holds within a bound, and click the page's button
/// until the mixer hears its first tone. Each OS's fixture creates the browser over its redirection and checks the rest.
/// </summary>
internal static class BrowserAudioScenario
{
    /// <summary>
    /// The tone, speech, tone page: a click plays a 0.4 s 440 Hz tone, then speaks, and the speech end event plays an 880 Hz
    /// tone, so both tones and the speech between them must reach the mixer.
    /// </summary>
    internal const string ToneSpeechTonePage = "<html><body style='margin:0'><button style='width:150px;height:80px' onclick='go()'>Audio</button><script>"
        + "function tone(f){const c=new AudioContext({sampleRate:48000});const o=c.createOscillator();const g=c.createGain();g.gain.value=0.25;o.frequency.value=f;o.connect(g).connect(c.destination);o.start();o.stop(c.currentTime+0.4);o.onended=()=>setTimeout(()=>c.close(),200);}"
        + "function go(){tone(440);const u=new SpeechSynthesisUtterance('fixture speech');u.onend=()=>tone(880);setTimeout(()=>speechSynthesis.speak(u),800);}"
        + "</script></body></html>";

    /// <summary>Pumps until <paramref name="done"/> holds or <paramref name="limit"/> passes, pausing 2 ms between pumps.</summary>
    /// <param name="pump">One pump of the browser and of what the OS's main thread must also run.</param>
    /// <param name="clock">The real clock the fixture child runs on.</param>
    /// <param name="limit">The bound.</param>
    /// <param name="done">The condition.</param>
    internal static void PumpUntil(Action pump, TimeProvider clock, TimeSpan limit, Func<bool> done)
    {
        long start = clock.GetTimestamp();
        while (!done() && clock.GetElapsedTime(start) < limit)
        {
            pump();
            Task.Delay(TimeSpan.FromMilliseconds(2), clock).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Waits for the page to be shown, then clicks its button at (40, 40), up to three times, until the mixer hears a tone:
    /// a click before the page is shown hits nothing. Each click is followed until its tone has ended by itself, so what is
    /// measured is the whole tone, not the part heard before the close.
    /// </summary>
    /// <param name="browser">The started browser.</param>
    /// <param name="pump">One pump of the browser and of what the OS's main thread must also run.</param>
    /// <param name="clock">The real clock the fixture child runs on.</param>
    /// <param name="shown">Whether the page is shown: loaded, and painted where the host delivers frames.</param>
    /// <param name="log">What the browser's audio sink received.</param>
    /// <param name="stage">Writes a progress marker.</param>
    internal static void ClickUntilTone(IPlatformBrowser browser, Action pump, TimeProvider clock, Func<bool> shown, SinkLog log, Action<string> stage)
    {
        PumpUntil(pump, clock, TimeSpan.FromSeconds(30), shown);
        Assert.True(shown(), $"The fixture page was not shown (ready {browser.IsReady}).");
        long painted = clock.GetTimestamp();
        PumpUntil(pump, clock, TimeSpan.FromMilliseconds(500), () => clock.GetElapsedTime(painted) >= TimeSpan.FromMilliseconds(500));
        for (int attempt = 1; attempt <= 3 && log.Tones().Count == 0; attempt++)
        {
            browser.MouseMove(40, 40, false);
            browser.MouseClick(40, 40, 0, false, 1);
            browser.MouseClick(40, 40, 0, true, 1);
            stage($"button clicked (attempt {attempt})");
            PumpUntil(pump, clock, TimeSpan.FromSeconds(4), () => log.Tones() is [{ Ended: true }, ..]);
        }
    }

    /// <summary>
    /// Plays <see cref="ToneSpeechTonePage"/>: clicks until the first tone, then pumps until the second tone has ended by
    /// itself or 30 s, and writes what the mixer heard.
    /// </summary>
    /// <param name="browser">The browser, started on <see cref="ToneSpeechTonePage"/>.</param>
    /// <param name="pump">One pump of the browser and of what the OS's main thread must also run.</param>
    /// <param name="clock">The real clock the fixture child runs on.</param>
    /// <param name="shown">Whether the page is shown: loaded, and painted where the host delivers frames.</param>
    /// <param name="log">What the browser's audio sink received, with the mixer's speech position.</param>
    /// <param name="mixer">The browser mixer's core.</param>
    /// <param name="stage">Writes a progress marker.</param>
    internal static void PlayToneSpeechTone(IPlatformBrowser browser, Action pump, TimeProvider clock, Func<bool> shown, SinkLog log, MixerCore mixer, Action<string> stage)
    {
        ClickUntilTone(browser, pump, clock, shown, log, stage);
        PumpUntil(pump, clock, TimeSpan.FromSeconds(30), () => log.Tones() is [_, .., { Ended: true }]);
        stage($"tones heard by the mixer: {string.Join(", ", log.Tones().Select(Describe))}; speech mixed {mixer.SpeechFramesMixed} frames");
    }

    /// <summary>
    /// Checks what <see cref="PlayToneSpeechTone"/> played: the first tone, the page speech, and the second tone after it
    /// reached the mixer, each tone whole (ended by itself before the close), and the browser audio ended cleanly.
    /// </summary>
    /// <param name="log">What the browser's audio sink received.</param>
    /// <param name="mixer">The browser mixer's core.</param>
    internal static void AssertToneSpeechTone(SinkLog log, MixerCore mixer)
    {
        IReadOnlyList<SinkLog.Tone> tones = log.Tones();
        AssertTonePitches(tones);
        AssertEnded(tones[0]);
        Assert.True(mixer.SpeechFramesMixed > MixerCore.SampleRate / 4, $"Page speech must reach the mixer; mixed {mixer.SpeechFramesMixed} frames.");
        AssertEnded(tones[^1]);
        AssertEndedCleanly(log, mixer);
    }

    /// <summary>
    /// Checks the tones' pitch and order: the first tone, 400 to 480 Hz, and the tone started by the speech end event, 820
    /// to 940 Hz, after speech.
    /// </summary>
    /// <param name="tones">The tones the mixer heard.</param>
    internal static void AssertTonePitches(IReadOnlyList<SinkLog.Tone> tones)
    {
        ArgumentNullException.ThrowIfNull(tones);
        Assert.True(tones.Count >= 2, $"Expected the first tone and the tone started by the speech end event; saw {tones.Count}.");
        Assert.InRange(tones[0].Hertz, 400, 480);
        Assert.InRange(tones[^1].Hertz, 820, 940);
        Assert.True(tones[^1].SpeechFramesBefore > 0, "The second tone must follow the speech the page waited for.");
    }

    /// <summary>Checks that a tone was heard whole: it stopped by itself before the close, so its pitch is the whole tone's.</summary>
    /// <param name="tone">The tone.</param>
    internal static void AssertEnded(SinkLog.Tone tone) =>
        Assert.True(tone.Ended, $"The tone must end by itself before the close, not be cut off: {Describe(tone)}.");

    /// <summary>Describes a tone for a stage line or a failure: its pitch, length, end and quiet stretches.</summary>
    /// <param name="tone">The tone.</param>
    /// <returns>The description.</returns>
    internal static string Describe(SinkLog.Tone tone) => string.Create(
        CultureInfo.InvariantCulture,
        $"{tone.Hertz:F0} Hz over {tone.Sounding} sounding of {tone.Samples} samples after {tone.SpeechFramesBefore} speech frames, {(tone.Ended ? "ended by itself" : "cut off")}, quiet stretches [{string.Join(", ", tone.Interruptions.Select(quiet => $"{quiet.Samples} at {quiet.StartSample}"))}]");

    /// <summary>Checks that the browser audio ended cleanly: no mixer failure, no sink error, and the stream stopped.</summary>
    /// <param name="log">What the browser's audio sink received.</param>
    /// <param name="mixer">The browser mixer's core.</param>
    internal static void AssertEndedCleanly(SinkLog log, MixerCore mixer)
    {
        Assert.Null(mixer.Failure);
        Assert.Empty(log.Errors);
        Assert.True(log.Stopped, "Shutdown must end the audio stream.");
    }

    /// <summary>
    /// Keeps what the browser's audio sink received beside the fixture's log, so a failed tone check can be read offline:
    /// <c>audio-packets.csv</c> (each packet's index, presentation time, frames, left-channel peak and the mixer's speech
    /// position when it arrived) and <c>audio-left.f32</c> (the left channel, 48 kHz mono 32-bit float, little-endian).
    /// </summary>
    /// <param name="log">What the browser's audio sink received.</param>
    /// <param name="directory">The fixture's artifact directory.</param>
    internal static void WriteEvidence(SinkLog log, string directory)
    {
        ArgumentNullException.ThrowIfNull(log);
        var csv = new StringBuilder("packet,pts_ms,frames,peak,speech_frames\n");
        using var samples = new MemoryStream();
        for (int index = 0; index < log.Packets.Count; index++)
        {
            float[] packet = log.Packets[index];
            float peak = packet.Length == 0 ? 0 : packet.Max(Math.Abs);
            _ = csv.Append(CultureInfo.InvariantCulture, $"{index},{log.PacketTimes[index]},{packet.Length},{peak:F5},{log.PacketSpeech[index]}\n");
            samples.Write(MemoryMarshal.AsBytes(packet.AsSpan()));
        }

        IFileWriter files = ServiceLookup.Get<IFileWriter>();
        files.WriteAllBytesAsync(Path.Combine(directory, "audio-packets.csv"), Encoding.UTF8.GetBytes(csv.ToString()), CancellationToken.None).GetAwaiter().GetResult();
        files.WriteAllBytesAsync(Path.Combine(directory, "audio-left.f32"), samples.ToArray(), CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Notes in <paramref name="log"/> how many packets arrived before the close was requested, so a tone still sounding
    /// then counts as cut off (<see cref="SinkLog.Tone.Ended"/>), then closes as <see cref="Close(IPlatformBrowser, Action, TimeProvider)"/>.
    /// </summary>
    /// <param name="browser">The started browser.</param>
    /// <param name="pump">One pump of the browser and of what the OS's main thread must also run.</param>
    /// <param name="clock">The real clock the fixture child runs on.</param>
    /// <param name="log">What the browser's audio sink received.</param>
    internal static void Close(IPlatformBrowser browser, Action pump, TimeProvider clock, SinkLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.PacketsAtCloseRequest = log.Packets.Count;
        Close(browser, pump, clock);
    }

    /// <summary>Requests the browser's close, pumps until CEF has closed it within 10 s, and shuts CEF down.</summary>
    /// <param name="browser">The started browser.</param>
    /// <param name="pump">One pump of the browser and of what the OS's main thread must also run.</param>
    /// <param name="clock">The real clock the fixture child runs on.</param>
    internal static void Close(IPlatformBrowser browser, Action pump, TimeProvider clock)
    {
        browser.RequestClose();
        PumpUntil(pump, clock, TimeSpan.FromSeconds(10), () => browser.IsClosed);
        Assert.True(browser.IsClosed, "CEF must complete browser closure before shutdown.");
        browser.Shutdown();
    }
}
