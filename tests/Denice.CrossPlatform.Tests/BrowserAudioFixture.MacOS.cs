// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Runs real CEF with the integrated browser-audio redirection on the fixture child's main thread, silently: the mixer's
/// output is a silent one that pulls the mixer as a device would, so nothing reaches any device.
/// A page tone, page speech rendered by AVFoundation, and a second tone started from the speech end event must all reach
/// the mixer, and CEF shutdown must leave no Chromium audio unit open.
/// </summary>
internal static class BrowserAudioFixture
{
    private const string Html = "<html><body style='margin:0'><button style='width:150px;height:80px' onclick='go()'>Audio</button><script>"
        + "function tone(f){const c=new AudioContext({sampleRate:48000});const o=c.createOscillator();const g=c.createGain();g.gain.value=0.25;o.frequency.value=f;o.connect(g).connect(c.destination);o.start();o.stop(c.currentTime+0.4);o.onended=()=>setTimeout(()=>c.close(),200);}"
        + "function go(){tone(440);const u=new SpeechSynthesisUtterance('fixture speech');u.onend=()=>tone(880);setTimeout(()=>speechSynthesis.speak(u),800);}"
        + "</script></body></html>";

    /// <summary>Runs the scenario; throws on any failed expectation.</summary>
    /// <param name="services">The real system services.</param>
    /// <param name="chromium">The browser host, as created or decorated.</param>
    /// <param name="directory">The fixture's working directory.</param>
    /// <param name="stage">Writes a progress marker.</param>
    internal static void Run(ISystemServices services, IChromiumHost chromium, string directory, Action<string> stage)
    {
        TimeProvider clock = services.Clock;
        nint app = MacApplication.Create();
        MacAudioRedirection redirection = MacAudioRedirection.Create();

        // The mixer's output pulls it like a device, through the Core Audio cycle the redirected streams read, without reaching one.
        using BrowserMixer audio = redirection.CreateMixer(SilentCoreAudioOutput);
        audio.Start(clock);
        MixerCore mixer = audio.Core;
        var log = new SinkLog { SpeechProgress = () => mixer.SpeechFramesMixed };
        IPlatformBrowserAudioSink sink = LoggingSink.Create(log);
        IPlatformBrowser browser = MacChromiumHost.CreateBrowser(chromium, audio, redirection);
        var frames = new FrameLog();
        string cache = Path.Combine(directory, "browser-" + services.Random.NewGuid().ToString("N"));
        Action pump = Pump(app, browser);
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(Html)), 400, 200, RecordingFrameSink.Create(frames), sink, cache, 0);
            stage("browser started with the audio redirection installed");
            BrowserAudioScenario.ClickUntilTone(browser, pump, clock, frames, log, stage);

            BrowserAudioScenario.PumpUntil(pump, clock, TimeSpan.FromSeconds(30), () => log.Tones().Count >= 2);
            stage($"tones heard by the mixer: {string.Join(", ", log.Tones().Select(tone => $"{tone.Hertz:F0} Hz after {tone.SpeechFramesBefore} speech frames"))}; speech mixed {mixer.SpeechFramesMixed} frames");
        }
        finally
        {
            BrowserAudioScenario.Close(browser, pump, clock);
        }

        IReadOnlyList<SinkLog.Tone> tones = log.Tones();
        Assert.True(tones.Count >= 2, $"Expected the first tone and the tone started by the speech end event; saw {tones.Count}.");
        Assert.InRange(tones[0].Hertz, 400, 480);
        Assert.True(mixer.SpeechFramesMixed > MixerCore.SampleRate / 4, $"Page speech must reach the mixer; mixed {mixer.SpeechFramesMixed} frames.");
        Assert.InRange(tones[^1].Hertz, 820, 940);
        Assert.True(tones[^1].SpeechFramesBefore > 0, "The second tone must follow the speech the page waited for.");
        Assert.Equal(0, AudioOutputRedirection.TrackedUnits);
        Assert.Contains("real starts of CEF units=0", AudioOutputRedirection.Report, StringComparison.Ordinal);
        Assert.Null(mixer.Failure);
        Assert.Empty(log.Errors);
        Assert.True(log.Stopped, "Shutdown must end the audio stream.");
        stage("browser audio verified: " + AudioOutputRedirection.Report + "; " + SpeechRedirection.Report);
    }

    /// <summary>One pump of the browser and of the Cocoa main thread.</summary>
    /// <param name="app">The NSApplication.</param>
    /// <param name="browser">The browser.</param>
    /// <returns>The pump.</returns>
    private static Action Pump(nint app, IPlatformBrowser browser) => () =>
    {
        // The main dispatch queue, where AVFoundation delivers rendered speech, drains while the run loop runs.
        nint pool = ObjectiveCRuntime.Shared.Call(ObjectiveCRuntime.Shared.Class("NSAutoreleasePool"), "new");
        try
        {
            nint evt = MacApplication.NextEvent(app);
            if (evt != 0)
            {
                _ = ObjectiveCRuntime.Shared.Call(app, "sendEvent:", evt);
            }

            browser.Pump();
        }
        finally
        {
            ObjectiveCRuntime.Shared.Release(pool);
        }
    };
}
