// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Browser;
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
    /// <summary>Runs the scenario on the fixture child's process-wide layer; throws on any failed expectation.</summary>
    /// <param name="layer">The fixture child's layer, over production with the browser host the scenario selected.</param>
    /// <param name="directory">The fixture's working directory.</param>
    /// <param name="stage">Writes a progress marker.</param>
    internal static void Run(TestLayer layer, string directory, Action<string> stage)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        IAppKitApplication app = ServiceLookup.Get<IAppKitApplication>();
        app.Start();

        // The mixer's output pulls it like a device, through the Core Audio cycle the redirected streams read, without reaching one.
        var log = new SinkLog();
        var frames = new FrameLog();
        using FakeMixerOutput output = SilentCoreAudioOutput();
        _ = layer.Use<IMixerOutput>(output)
            .Use(RecordingFrameSink.Create(frames))
            .Use(LoggingSink.Create(log));
        using BrowserMixer audio = ServiceLookup.Get<BrowserMixer>();
        audio.Start(clock);
        MixerCore mixer = ServiceLookup.Get<MixerCore>();
        log.SpeechProgress = () => mixer.SpeechFramesMixed;
        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
        string cache = Path.Combine(directory, "browser-" + ServiceLookup.Get<IRandomGenerator>().NewGuid().ToString("N"));
        Action pump = Pump(app, browser);
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(BrowserAudioScenario.ToneSpeechTonePage)), 400, 200, cache, 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);
            stage("browser started with the audio redirection installed");
            BrowserAudioScenario.PlayToneSpeechTone(browser, pump, clock, () => browser.IsReady && frames.Frames >= 1, log, mixer, stage);
        }
        finally
        {
            BrowserAudioScenario.Close(browser, pump, clock);
            BrowserAudioScenario.WriteEvidence(log, directory);
        }

        AudioOutputRedirection units = ServiceLookup.Get<AudioOutputRedirection>();
        BrowserAudioScenario.AssertToneSpeechTone(log, mixer);
        Assert.Equal(0, units.TrackedUnits);
        Assert.Contains("real starts of CEF units=0", units.Report, StringComparison.Ordinal);
        stage("browser audio verified: " + units.Report + "; " + ServiceLookup.Get<SpeechRedirection>().Report);
    }

    /// <summary>Runs the second-instance scenario (<see cref="SecondBrowserScenario"/>) on the AppKit main thread, silently.</summary>
    /// <param name="layer">The fixture child's layer, over production with the browser host the scenario selected.</param>
    /// <param name="directory">The fixture's working directory.</param>
    /// <param name="stage">Writes a progress marker.</param>
    internal static void RunSecondBrowser(TestLayer layer, string directory, Action<string> stage)
    {
        IAppKitApplication app = ServiceLookup.Get<IAppKitApplication>();
        app.Start();
        using FakeMixerOutput output = SilentCoreAudioOutput();
        SecondBrowserScenario.RunOnSilentMixer(layer, output, browser => Pump(app, browser), ServiceLookup.Get<TimeProvider>(), directory, stage);
    }

    /// <summary>One pump of the browser and of the AppKit main thread.</summary>
    /// <param name="app">The AppKit application.</param>
    /// <param name="browser">The browser.</param>
    /// <returns>The pump.</returns>
    private static Action Pump(IAppKitApplication app, IPlatformBrowser browser) => () =>
    {
        // The main dispatch queue, where AVFoundation delivers rendered speech, drains while the run loop runs.
        nint pool = app.CreatePool();
        try
        {
            nint evt = app.NextEvent();
            if (evt != 0)
            {
                app.SendEvent(evt);
            }

            browser.PumpAndBeginFrame();
        }
        finally
        {
            app.ReleasePool(pool);
        }
    };
}
