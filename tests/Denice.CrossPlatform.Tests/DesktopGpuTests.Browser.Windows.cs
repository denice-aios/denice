// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Browser;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows CEF browser fixture with software graphics, for the Windows legs, which have no GPU: real CEF on Direct3D 11
/// with WARP (<see cref="SoftwareGraphicsChromiumHost.D3D11Warp"/>) on a fixture child's main thread, with the Windows
/// browser-audio redirection. A page tone, page speech through Chromium's SAPI voice, and a second tone started from the
/// speech end event must all reach the browser mixer, whose output pulls it like a device without reaching one.
/// </summary>
public sealed partial class DesktopGpuTests
{
    private const string SoftwareBrowserAudioScenario = "software-browser-audio";

    /// <summary>Runs the browser-audio scenario in a bounded child of this executable, whose main thread CEF runs on.</summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "SoftwareGraphics")]
    public async Task RedirectedBrowserAudioAndPageSpeechReachTheMixerWithSoftwareGraphics()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "software-fixture-output", SoftwareBrowserAudioScenario);
        int exitCode = await FixtureChildProcess.RunAsync(services, _output, SoftwareBrowserAudioScenario, directory, [], static (_, _) => Task.CompletedTask);
        Assert.Equal(0, exitCode);
    }

    /// <summary>Runs only the selected browser fixture, on the OS main thread.</summary>
    private static int Main(string[] args)
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        FixtureChildProcess.Begin(services);
        if (args.Length != 2 || !string.Equals(args[0], SoftwareBrowserAudioScenario, StringComparison.Ordinal))
        {
            return 2;
        }

        FixtureChildProcess.Stage(services, "start " + args[0]);
        AssertSoftwareBrowserAudio(services, args[1]);
        services.Console.WriteLine("Native fixture completed: " + args[0]);
        return 0;
    }

    private static void AssertSoftwareBrowserAudio(ISystemServices services, string output)
    {
        TimeProvider clock = services.Clock;
        using var speakers = new FakeMixerOutput();
        using BrowserMixer audio = BrowserMixer.Create((_, _) => speakers);
        audio.Start(clock);
        MixerCore mixer = audio.Core;
        var log = new SinkLog { SpeechProgress = () => mixer.SpeechFramesMixed };
        IPlatformBrowser browser = WindowsChromiumHost.CreateBrowser(new SoftwareGraphicsChromiumHost(WindowsChromiumHost.CreateHost(), SoftwareGraphicsChromiumHost.D3D11Warp), audio);
        var frames = new FrameLog();
        Action pump = browser.Pump;
        Action<string> stage = text => FixtureChildProcess.Stage(services, text);

        // The redirection's trace (endpoint lookups, SAPI voice, streams) goes to the fixture log, so a missing tone or
        // speech says where it stopped.
        AudioTrace.Use(new StageProbe(stage));
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(BrowserAudioScenario.ToneSpeechTonePage)), 400, 200, RecordingFrameSink.Create(frames), LoggingSink.Create(log), Path.Combine(output, "browser-audio-cache"), 0);
            stage("browser started with the audio redirection installed");
            BrowserAudioScenario.PlayToneSpeechTone(browser, pump, clock, () => browser.IsReady, log, mixer, stage);
        }
        finally
        {
            BrowserAudioScenario.Close(browser, pump, clock);
        }

        stage($"accelerated frames {frames.Frames}; mixer output cycles {speakers.Cycles}");
        BrowserAudioScenario.AssertToneSpeechTone(log, mixer);
    }

    /// <summary>Writes the redirection's trace events to the fixture log.</summary>
    /// <param name="stage">Writes a progress marker.</param>
    private sealed class StageProbe(Action<string> stage) : IRedirectionProbe
    {
        public void Note(string text) => stage("trace: " + text);

        public void Count(string name, long amount)
        {
        }

        public void Call(nint handle, string call, string? detail)
        {
        }

        public void OwnHandle(nint handle)
        {
        }
    }
}
