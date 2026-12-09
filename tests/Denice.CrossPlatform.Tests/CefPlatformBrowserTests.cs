// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The one CEF browser's state machine on every OS, against a CEF runtime with no CEF (<see cref="FakeChromiumRuntime"/>):
/// start order, the redirected audio's lifetime, the pump's failure rethrow, navigation, viewport, input, close and
/// shutdown. The CEF handler shells only translate callbacks into <see cref="BrowserState"/> (BrowserStateTests).
/// </summary>
public sealed partial class CefPlatformBrowserTests : IDisposable
{
    private static readonly Uri Page = new("http://127.0.0.1:5000/app#start");

    // Short waits end at once on a clock that stands still, so the mixer's first-cycle wait never times out on a slow host.
    private readonly InstantWaitClock _clock = InstantWaitClock.Create();
    private readonly FakeChromiumRuntime _runtime = new();
    private readonly SinkLog _audioLog = new();
    private readonly PopupLog _frames = new();
    private readonly FakeMixerOutput _output = new();
    private readonly MixerCore _core = new();
    private readonly FakeAudioRedirection _redirection;
    private readonly StatusLog _status = new();
    private readonly FakeProcessExits _exits = new();
    private readonly RecordingConsole _console = new();

    public CefPlatformBrowserTests() => _redirection = new FakeAudioRedirection(_runtime.Events);

    public void Dispose() => _output.Dispose();

    [Fact]
    public void Start_LoadsCefThenRedirectsAudioThenInitializesThenCreatesTheBrowser()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();

        // The setting webengine.gpuProcess: in-process (not what ships): CEF starts with the graphics inside Denice.
        browser.Start(Page, 640, 360, "/cache", 9222, gpuOwnProcess: false);

        Assert.Equal(["load", "redirect audio", "initialize /cache 9222 in-process", "create " + Page.AbsoluteUri], _runtime.Events);
        Assert.Same(_core, _redirection.Core);
        Assert.Same(_clock, _redirection.Clock);
        Assert.False(browser.IsClosed);
        Assert.False(browser.IsReady);
        Assert.Null(browser.LastLoadError);
        Assert.Null(browser.OrbSlot);
        BrowserState state = _runtime.State!;
        Assert.Equal((640, 360), (state.Width, state.Height));
        Assert.True(state.Pending);
        Assert.Same(Page, state.Requested);
    }

    [Fact]
    public async Task Start_WithTheGraphicsInTheirOwnProcess_GivesCefTheAnnouncementSwitch_AndShutdownStopsWatching()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();

        browser.Start(Page, 640, 360, "/cache", 0, gpuOwnProcess: true);
        string initialize = Assert.Single(_runtime.Events, entry => entry.StartsWith("initialize ", StringComparison.Ordinal));
        string announce = initialize["initialize /cache 0 ".Length..];
        Assert.Matches("^[0-9]+:0{30}aa$", announce);

        // The graphics process announces itself on that port: it is the current one, but not Up until the page draws.
        using (var helper = new System.Net.Sockets.TcpClient())
        {
            await helper.ConnectAsync(System.Net.IPAddress.Loopback, int.Parse(announce[..announce.IndexOf(':', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture));
            await helper.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes(announce[(announce.IndexOf(':', StringComparison.Ordinal) + 1)..] + " 41\n"));
        }

        GraphicsProcessReporter reporter = ServiceLookup.Get<GraphicsProcessReporter>();
        Assert.True(SpinWait.SpinUntil(() => reporter.Current == 41, TimeSpan.FromSeconds(30)));
        browser.RequestClose();
        _runtime.State!.OnBeforeClose();
        browser.Shutdown();

        // Its end with CEF's is Denice closing, not the part going down.
        _exits.Exit(41, 0);
        Assert.Empty(_status.Reports);
        Assert.Matches("^webengine.graphics process=41 started ms=[0-9]+\n$", _console.Output);
    }

    [Fact]
    public void Pump_CarriesOutARequestedGraphicsCrash_Once_OnTheWebEnginesOwnCrashPage()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: true);
        _runtime.Events.Clear();

        browser.Pump();
        ServiceLookup.Get<IGraphicsCrashTrigger>().Request();
        browser.Pump();
        browser.Pump();

        Assert.Equal(["message loop", "message loop", "load url chrome://gpucrash/", "message loop"], _runtime.Events);
        browser.RequestClose();
        _runtime.State!.OnBeforeClose();
        browser.Shutdown();
    }

    [Fact]
    public void Pump_AfterTheGraphicsProcessIsLost_ClosesTheBrowser_ThenOpensTheRequestedPageInANewOne()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: true);
        BrowserState state = _runtime.State!;
        BrowserHandle old = _runtime.Handle!;
        state.OnLoadStart(true);
        state.OnLoadEnd(true, Page.AbsoluteUri, 200);
        state.OnPopupShow(_frames, true);
        _runtime.Events.Clear();

        ServiceLookup.Get<GraphicsLosses>().Ask();
        ServiceLookup.Get<GraphicsLosses>().Ask();
        browser.Pump();
        browser.Pump();
        Assert.Equal(["message loop", "close", "message loop"], _runtime.Events);
        Assert.Equal(["True 0,0 0x0", "False 0,0 0x0"], _frames.Popups);

        state.OnBeforeClose();
        Assert.False(browser.IsClosed);
        browser.Pump();
        browser.Pump();

        Assert.Equal(["message loop", "close", "message loop", "message loop", "create " + Page.AbsoluteUri, "message loop"], _runtime.Events);
        Assert.Equal([old], _runtime.View.Released);
        Assert.NotSame(old, _runtime.Handle);
        Assert.False(browser.IsClosed);
        Assert.False(browser.IsReady);
        Assert.True(state.Pending);
        browser.RequestClose();
        state.OnBeforeClose();
        browser.Shutdown();
    }

    [Fact]
    public void Pump_AfterTheGraphicsProcessIsLost_OpensTheNewBrowserAtOnce_WhenCefClosesTheOldOneInsideClose()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: true);
        BrowserState state = _runtime.State!;
        _runtime.View.OnClose = state.OnBeforeClose;
        _runtime.Events.Clear();

        ServiceLookup.Get<GraphicsLosses>().Ask();
        browser.Pump();

        Assert.Equal(["message loop", "close", "create " + Page.AbsoluteUri], _runtime.Events);
        Assert.False(browser.IsClosed);
        _runtime.View.OnClose = null;
        browser.RequestClose();
        state.OnBeforeClose();
        browser.Shutdown();
    }

    [Fact]
    public void Pump_WhileDeniceClosesTheBrowser_ReplacesNothing_EvenMidReplacement()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: true);
        BrowserState state = _runtime.State!;
        ServiceLookup.Get<GraphicsLosses>().Ask();
        browser.Pump();
        _runtime.Events.Clear();

        browser.RequestClose();
        state.OnBeforeClose();
        ServiceLookup.Get<GraphicsLosses>().Ask();
        browser.Pump();

        // Only DENICE's own close, and no new browser.
        Assert.Equal(["close", "message loop"], _runtime.Events);
        Assert.True(browser.IsClosed);
        browser.Shutdown();
    }

    [Fact]
    public void Start_BeforeTheMixerStarted_ThrowsBeforeCefInitializes()
    {
        using TestLayer layer = Begin();
        var browser = new CefPlatformBrowser();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess));

        Assert.Contains("must start before the browser", error.Message, StringComparison.Ordinal);
        Assert.Equal(["load"], _runtime.Events);
        browser.Pump();
        browser.Shutdown();
        Assert.Equal(["load"], _runtime.Events);
    }

    [Fact]
    public void Start_Twice_Throws()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);

        Assert.Throws<InvalidOperationException>(() => browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess));
    }

    [Fact]
    public void Start_WhenCreationFailsAfterTheBrowserExists_RequestsCloseAndRethrows()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var failure = new InvalidOperationException("created then failed");
        _runtime.CreateFailure = failure;
        var browser = new CefPlatformBrowser();

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess)));

        Assert.Equal("close", _runtime.Events[^1]);
        Assert.True(_runtime.State!.Closing);
        Assert.False(browser.IsClosed);
    }

    [Fact]
    public void Start_WhenNoBrowserWasCreated_ShutsCefDownAndRethrows()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        _runtime.CreateFailure = new InvalidOperationException("CEF did not create the native application browser.");
        _runtime.CreatesBeforeFailing = false;
        var browser = new CefPlatformBrowser();

        Assert.Throws<InvalidOperationException>(() => browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess));

        Assert.Equal("shutdown", _runtime.Events[^1]);
        Assert.True(browser.IsClosed);
    }

    [Fact]
    public void BeginFrame_AsksTheLiveBrowserForAFrame_ButNotBeforeItExistsOrWhileItCloses()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.BeginFrame();
        browser.Start(Page, 640, 360, "/cache", 9222, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);

        browser.BeginFrame();
        browser.RequestClose();
        browser.BeginFrame();

        Assert.Equal(1, _runtime.Events.Count(name => string.Equals(name, "begin frame", StringComparison.Ordinal)));
        Assert.Equal("close", _runtime.Events[^1]);
    }

    [Fact]
    public void Pump_BeforeStart_DoesNothing()
    {
        using TestLayer layer = Begin();
        var browser = new CefPlatformBrowser();

        browser.Pump();
        browser.Shutdown();

        Assert.Empty(_runtime.Events);
    }

    [Fact]
    public void Pump_RunsCefThenDrainsTheMixedAudio_AndRethrowsACallbackFailureOnce()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);
        _ = _core.Failures.Record(CallbackSites.MixerRender, new AudioDeviceException("device lost"));
        _runtime.OnMessageLoop = () => _runtime.State!.OnCpuPaint();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(browser.Pump);

        Assert.Equal("CEF produced CPU pixels instead of the required GPU buffer.", error.Message);
        Assert.Equal(["device lost"], _audioLog.Errors);
        _runtime.OnMessageLoop = null;
        browser.Pump();
        Assert.Equal(2, _runtime.Events.Count(entry => string.Equals(entry, "message loop", StringComparison.Ordinal)));
    }

    [Fact]
    public void Navigate_RequestsTheNewDocumentAndResetsReadiness()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);
        BrowserState state = _runtime.State!;
        state.OnLoadStart(true);
        state.OnLoadEnd(true, Page.AbsoluteUri, 500);
        Assert.NotNull(browser.LastLoadError);
        var next = new Uri("http://127.0.0.1:5000/next");

        browser.Navigate(next);

        Assert.Equal("load url " + next.AbsoluteUri, _runtime.Events[^1]);
        Assert.Null(browser.LastLoadError);
        Assert.False(browser.IsReady);
        Assert.True(state.Pending);
        Assert.Same(next, state.Requested);
        Assert.Throws<ArgumentNullException>(() => browser.Navigate(null!));
    }

    [Fact]
    public void Resize_SetsTheViewportBeforeCefReadsItBack()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);

        browser.Resize(1280, 720);

        Assert.Equal((1280, 720), (_runtime.State!.Width, _runtime.State.Height));
        Assert.Equal("resized", _runtime.Events[^1]);
    }

    [Fact]
    public void Input_ReachesTheLiveBrowser_AndNothingAfterItClosed()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.MouseMove(1, 2, false);
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);

        browser.MouseMove(3, 4, true);
        browser.MouseClick(5, 6, 2, true, 2);
        browser.MouseWheel(7, 8, 0, -120);
        _runtime.State!.OnBeforeClose();
        browser.MouseClick(9, 9, 0, false, 1);

        Assert.Equal(["move 3,4 True", "click 5,6 2 True 2", "wheel 7,8 0,-120"], _runtime.Events.Skip(4));
        Assert.Same(_runtime.Handle, Assert.Single(_runtime.View.Released));
    }

    [Fact]
    public void Shutdown_BeforeTheBrowserClosed_Throws_ThenShutsCefDownAndFinishesTheAudio()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);

        Assert.Throws<InvalidOperationException>(browser.Shutdown);
        browser.RequestClose();
        Assert.Equal("close", _runtime.Events[^1]);
        _runtime.State!.OnBeforeClose();
        browser.Shutdown();
        browser.Shutdown();

        Assert.True(browser.IsClosed);
        int closed = _runtime.Events.IndexOf("close") + 1;
        Assert.Equal([.. Enumerable.Repeat("message loop", CefPlatformBrowser.DrainQuietSlices), "shutdown"], _runtime.Events.GetRange(closed, _runtime.Events.Count - closed));
        Assert.Single(_runtime.Events, entry => string.Equals(entry, "shutdown", StringComparison.Ordinal));
        Assert.True(_audioLog.Stopped);
        Assert.Empty(_audioLog.Errors);
    }

    [Fact]
    public void Shutdown_PumpsTheClosedBrowserUntilNoPaintArrivesForTheQuietSlices_ThenShutsCefDown()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);
        browser.RequestClose();
        _runtime.State!.OnBeforeClose();
        int pumps = 0;

        // Readbacks still in flight land as paints during the first three pumps after the close.
        _runtime.OnMessageLoop = () =>
        {
            if (++pumps <= 3)
            {
                _runtime.State.OnPaint();
            }
        };
        _runtime.Events.Clear();
        browser.Shutdown();

        Assert.Equal([.. Enumerable.Repeat("message loop", 3 + CefPlatformBrowser.DrainQuietSlices), "shutdown"], _runtime.Events);
    }

    [Fact]
    public void Shutdown_EndsTheDrainAtItsLimitWhilePaintsKeepArriving()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10, "/cache", 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);
        browser.RequestClose();
        _runtime.State!.OnBeforeClose();
        _runtime.OnMessageLoop = _runtime.State.OnPaint;
        _runtime.Events.Clear();

        browser.Shutdown();

        Assert.Equal([.. Enumerable.Repeat("message loop", CefPlatformBrowser.DrainLimitSlices), "shutdown"], _runtime.Events);
    }

    /// <summary>
    /// Begins the test's layer: the browser gets this test's runtime, view, mixer, output, redirection, audio sink and
    /// clock, and any other service fails.
    /// </summary>
    /// <summary>Starts the layer's browser mixer, which the browser needs before it starts; the test stops it on its layer.</summary>
    /// <returns>The started mixer.</returns>
    private BrowserMixer StartMixer()
    {
        BrowserMixer mixer = ServiceLookup.Get<BrowserMixer>();
        mixer.Start(_clock);
        return mixer;
    }

    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail)
        .Shared<IGraphicsCrashTrigger>(_ => new GraphicsCrashTrigger())
        .RecordsCallbackFailures()
        .Use(RecordingStatus.Create(_status))
        .Use<IProcessExits>(_exits)
        .Use<IRandomGenerator>(FixedGuidFactory.Create())
        .Use(_console.Console)
        .Use(TestRunClock.Create(_clock))
        .Shared(_ => new GraphicsCrashRequests())
        .Shared(_ => new GraphicsLosses())
        .Shared(_ => new GraphicsAnnouncements())
        .Shared(_ => new GraphicsProcessReporter())
        .Use<TimeProvider>(_clock)
        .Use<IChromiumRuntime>(_runtime)
        .Use<IBrowserView>(_runtime.View)
        .Use(_core)
        .Use<IMixerOutput>(_output)
        .Shared(_ => new BrowserMixer())
        .Use<IBrowserAudioRedirection>(_redirection)
        .Use(LoggingSink.Create(_audioLog))
        .Use<IPlatformBrowserFrameSink>(_frames);
}
