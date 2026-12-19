// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows CEF browser fixture with software graphics, for the Windows legs, which have no GPU: real CEF on Direct3D 11
/// with WARP (<see cref="SoftwareGraphicsChromiumHost.D3D11Warp"/>) on a fixture child's main thread, with the Windows
/// browser-audio redirection installed into a mixer whose output pulls it like a device without reaching one. The browser
/// must hand over accelerated frames and stop cleanly. What the mixer hears of the page's tone and speech is logged, not
/// checked: the hosted Windows runners have no audio endpoint, and the mixer heard neither (CI 46476456030), so the audio
/// checks wait on a decision about an endpoint for these runners. The child runs on production's services, with the
/// fixture's mixer output, sinks and trace probe, and the software graphics around the Windows host, on its layer.
/// </summary>
public sealed partial class DesktopGpuTests
{
    private const string SoftwareBrowserScenario = "software-browser";
    private const string SoftwareSecondBrowserScenario = "software-" + SecondBrowserScenario.Name;

    /// <summary>Runs the browser scenario in a bounded child of this executable, whose main thread CEF runs on.</summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "SoftwareGraphics")]
    public async Task CefBrowserPaintsAndStopsCleanlyWithSoftwareGraphics()
    {
        using TestLayer t = TestLookup.BeginReal();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "software-fixture-output", SoftwareBrowserScenario);
        await FixtureChildProcess.RunToSuccessAsync(_output, SoftwareBrowserScenario, directory, [], static (_, _) => Task.CompletedTask);
    }

    /// <summary>
    /// A second browser instance with its own request context beside DENICE's own (<see cref="SecondBrowserScenario"/>),
    /// on the Windows GPU.
    /// </summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "GpuHardware")]
    public Task SecondBrowserInstanceRunsInItsOwnRequestContext() => RunBrowserScenarioAsync(_output, SecondBrowserScenario.Name);

    /// <summary>The same with software graphics, for the Windows legs, which have no GPU.</summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "SoftwareGraphics")]
    public Task SecondBrowserInstanceRunsInItsOwnRequestContextWithSoftwareGraphics() => RunBrowserScenarioAsync(_output, SoftwareSecondBrowserScenario);

    private static async Task RunBrowserScenarioAsync(ITestOutputHelper output, string scenario)
    {
        using TestLayer t = TestLookup.BeginReal();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "fixture-output", scenario);
        await FixtureChildProcess.RunToSuccessAsync(output, scenario, directory, [], static (_, _) => Task.CompletedTask).ConfigureAwait(false);
    }

    /// <summary>Runs only the selected browser fixture, on the OS main thread.</summary>
    /// <remarks>
    /// A managed exception it ends with is reported and exits it with <see cref="FixtureChildProcess.FailedExitCode"/>. A
    /// case of the locator's life (<see cref="LocatorLife"/>) is handed over first, before anything starts the locator.
    /// </remarks>
    private static int Main(string[] args) =>
        UnstableTests.Listed(args, typeof(DesktopGpuTests).Assembly) || LocatorLife.Ran(args) ? 0 : FixtureChildProcess.RunMain(() => RunFixture(args));

    /// <summary>The fixture child's Main body.</summary>
    private static int RunFixture(string[] args)
    {
        // The child runs one scenario: its layer is the whole process's, so threads the OS starts (Chromium's audio
        // and COM calls, the mixer's render) see the scenario's fakes. Its home is its scenario's folder in the fixture's
        // output folder, so the browser's cache and chromium.log stay with the fixture's evidence.
        using TestLayer t = TestLookup.BeginForProcess(Unfaked.Production, FixtureChildProcess.Home(args));
        FixtureChildProcess.Begin(t);
        Action<TestLayer, string>? scenario = args.Length != 2 ? null : args[0] switch
        {
            SoftwareBrowserScenario => AssertSoftwareBrowser,
            SecondBrowserScenario.Name => (layer, _) => AssertSecondBrowser(layer, software: false),
            SoftwareSecondBrowserScenario => (layer, _) => AssertSecondBrowser(layer, software: true),
            ScreenSlice.Scenario => AssertScreen,
            DiagnosticsSlice.Scenario => AssertDiagnostics,
            _ => null,
        };
        if (scenario is null)
        {
            return 2;
        }

        FixtureChildProcess.Stage("start " + args[0]);
        scenario(t, args[1]);
        ServiceLookup.Get<IConsole>().WriteLine("Native fixture completed: " + args[0]);
        return 0;
    }

    private static void AssertSoftwareBrowser(TestLayer t, string output)
    {
        // The fixture child measures real time on the real clock.
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using var speakers = new FakeMixerOutput();
        var frames = new FrameLog();
        Action<string> stage = FixtureChildProcess.Stage;
        MixerCore mixer = ServiceLookup.Get<MixerCore>();
        var log = new SinkLog { SpeechProgress = () => mixer.SpeechFramesMixed };

        // The redirection's trace (endpoint lookups, SAPI voice, streams) goes to the fixture log, so a missing tone or
        // speech says where it stopped.
        t.Use<IMixerOutput>(speakers)
            .Use<IPlatformBrowserFrameSink>(RecordingFrameSink.Create(frames))
            .Use<IPlatformBrowserAudioSink>(LoggingSink.Create(log))
            .Use<IRedirectionProbe>(new StageProbe(stage))
            .Wrap<IChromiumHost>(host => new SoftwareGraphicsChromiumHost(host, SoftwareGraphicsChromiumHost.D3D11Warp));
        using BrowserMixer audio = ServiceLookup.Get<BrowserMixer>();
        audio.Start(clock);
        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
        Action pump = browser.PumpAndBeginFrame;
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(BrowserAudioScenario.ToneSpeechTonePage)), 400, 200);
            stage("browser started with the audio redirection installed");
            BrowserAudioScenario.ClickUntilTone(browser, pump, clock, () => browser.IsReady, log, stage);
        }
        finally
        {
            BrowserAudioScenario.Close(browser, pump, clock);
        }

        stage($"accelerated frames {frames.Frames}; tones heard by the mixer {log.Tones().Count}; speech mixed {mixer.SpeechFramesMixed} frames; mixer output cycles {speakers.Cycles}");
        Assert.True(frames.Frames > 0, "CEF on Direct3D 11 with WARP must hand over accelerated frames.");
        BrowserAudioScenario.AssertEndedCleanly(log, mixer);
    }

    private static void AssertSecondBrowser(TestLayer t, bool software)
    {
        if (software)
        {
            t.Wrap<IChromiumHost>(host => new SoftwareGraphicsChromiumHost(host, SoftwareGraphicsChromiumHost.D3D11Warp));
        }

        using var speakers = new FakeMixerOutput();
        SecondBrowserScenario.RunOnSilentMixer(t, speakers, browser => browser.PumpAndBeginFrame, ServiceLookup.Get<TimeProvider>(), FixtureChildProcess.Stage);
    }

    /// <summary>Writes the redirection's trace events to the fixture log.</summary>
    /// <param name="stage">Writes a progress marker.</param>
    private sealed class StageProbe(Action<string> stage) : IRedirectionProbe
    {
        public void Note(string text) => stage("trace: " + text);

        public void Count(string name, long amount)
        {
        }

        public void RecordCall(Handle stream, string name, string? detail)
        {
        }

        public void OwnHandle(Handle stream)
        {
        }
    }
}
