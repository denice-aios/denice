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
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(BrowserAudioScenario.ToneSpeechTonePage)), 400, 200, RecordingFrameSink.Create(frames), sink, cache, 0);
            stage("browser started with the audio redirection installed");
            BrowserAudioScenario.PlayToneSpeechTone(browser, pump, clock, () => browser.IsReady && frames.Frames >= 1, log, mixer, stage);
        }
        finally
        {
            BrowserAudioScenario.Close(browser, pump, clock);
            BrowserAudioScenario.WriteEvidence(services, log, directory);
        }

        BrowserAudioScenario.AssertToneSpeechTone(log, mixer);
        Assert.Equal(0, AudioOutputRedirection.TrackedUnits);
        Assert.Contains("real starts of CEF units=0", AudioOutputRedirection.Report, StringComparison.Ordinal);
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
