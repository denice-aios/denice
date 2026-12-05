// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser's redirected audio on every OS, over a started mixer with a test output and a redirection with no OS: it is
/// installed only into a started mixer, drained on each pump, and finished after CEF shutdown, reporting streams that
/// outlived CEF.
/// </summary>
public sealed class RedirectedBrowserAudioTests : IDisposable
{
    // Short waits end at once on a clock that stands still, so the mixer's first-cycle wait never times out on a slow host.
    private readonly InstantWaitClock _clock = InstantWaitClock.Create();
    private readonly List<string> _events = [];
    private readonly SinkLog _log = new();
    private readonly FakeMixerOutput _output = new();
    private readonly MixerCore _core = new();
    private readonly FakeAudioRedirection _redirection;

    public RedirectedBrowserAudioTests() => _redirection = new FakeAudioRedirection(_events);

    public void Dispose() => _output.Dispose();

    [Fact]
    public void Install_IntoAStartedMixer_RedirectsIntoItsCoreOnItsClock()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var audio = new RedirectedBrowserAudio();

        audio.Install();

        Assert.Equal(["redirect audio"], _events);
        Assert.Same(_core, _redirection.Core);
        Assert.Same(_clock, _redirection.Clock);
    }

    [Fact]
    public void Install_BeforeTheMixerStarted_Throws()
    {
        using TestLayer layer = Begin();
        var audio = new RedirectedBrowserAudio();

        Assert.Throws<InvalidOperationException>(audio.Install);
        Assert.Empty(_events);
    }

    [Fact]
    public void PumpAndFinish_BeforeInstall_HandNothingOver()
    {
        using TestLayer layer = Begin();
        var audio = new RedirectedBrowserAudio();

        audio.Pump();
        audio.Finish();

        Assert.False(_log.Stopped);
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public async Task Pump_HandsTheMixedSpeechAndTheFirstFailureToTheSink()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var audio = new RedirectedBrowserAudio();
        audio.Install();
        _core.QueueSpeech([.. Enumerable.Repeat(0.5f, 480)]);
        _ = _core.Failures.Record(CallbackSites.MixerRender, new AudioDeviceException("device lost"));

        // The fake output paces its cycles on the clock, so on a clock that stands still it renders only one second
        // (InstantLimit) ahead and then waits on the fake clock for ever; on a busy host it can get there before the speech
        // is queued. The wait therefore moves the clock one output period per pause, so the output always renders again,
        // and is bounded by the output's rendered cycles, not by elapsed real time or a count of pauses: 480 speech frames
        // fit in the first cycles, so 100 cycles without them is a failure.
        long started = _output.Cycles;
        while (_core.SpeechFramesDone < 480 && _output.Cycles - started < 100)
        {
            _clock.Time.Advance(_output.Period);
            await Task.Delay(_output.Period, _clock);
        }

        audio.Pump();

        Assert.Equal(new AudioFormat(2, MixerCore.SampleRate), _log.Format);
        Assert.Contains(_log.Packets, packet => packet.Contains(0.5f));
        Assert.Equal(["device lost"], _log.Errors);
    }

    [Fact]
    public void Finish_ReportsStreamsThatOutlivedCef_ThenEndsTheStream()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var audio = new RedirectedBrowserAudio();
        audio.Install();
        _redirection.OpenStreams = 2;

        audio.Finish();
        audio.Finish();

        Assert.Equal(["2 redirected browser audio streams were still open after CEF shutdown."], _log.Errors);
        Assert.True(_log.Stopped);
    }

    /// <summary>
    /// Begins the test's layer: the test's clock, mixer core, output, redirection and sink, and a browser mixer of its own
    /// over them.
    /// </summary>
    private TestLayer Begin() => TestLookup.Begin(Unfaked.Production)
        .Use<TimeProvider>(_clock)
        .Use(_core)
        .Use<IMixerOutput>(_output)
        .Shared(_ => new BrowserMixer())
        .Use<IBrowserAudioRedirection>(_redirection)
        .Use(LoggingSink.Create(_log));

    /// <summary>Starts the layer's browser mixer; the test stops it on its layer.</summary>
    /// <returns>The started mixer.</returns>
    private BrowserMixer StartMixer()
    {
        BrowserMixer mixer = ServiceLookup.Get<BrowserMixer>();
        mixer.Start(_clock);
        return mixer;
    }
}
