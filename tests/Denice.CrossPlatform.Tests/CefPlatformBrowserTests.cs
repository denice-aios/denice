// Copyright (c) Denice.ai. All rights reserved.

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
public sealed class CefPlatformBrowserTests : IDisposable
{
    private static readonly Uri Page = new("http://127.0.0.1:5000/app#start");

    // Short waits end at once on a clock that stands still, so the mixer's first-cycle wait never times out on a slow host.
    private readonly InstantWaitClock _clock = InstantWaitClock.Create();
    private readonly FakeChromiumRuntime _runtime = new();
    private readonly SinkLog _audioLog = new();
    private readonly PopupLog _frames = new();
    private readonly FakeMixerOutput _output = new();
    private readonly BrowserMixer _mixer;
    private readonly FakeAudioRedirection _redirection;

    public CefPlatformBrowserTests()
    {
        _mixer = BrowserMixer.Create((_, _) => _output);
        _redirection = new FakeAudioRedirection(_runtime.Events);
    }

    private IPlatformBrowserAudioSink Audio => LoggingSink.Create(_audioLog);

    public void Dispose()
    {
        _mixer.Dispose();
        _output.Dispose();
    }

    [Fact]
    public void Start_LoadsCefThenRedirectsAudioThenInitializesThenCreatesTheBrowser()
    {
        _mixer.Start(_clock);
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, RedirectedBrowserAudio.Create(_mixer, _redirection));

        browser.Start(Page, 640, 360, _frames, Audio, "/cache", 9222);

        Assert.Equal(["load", "redirect audio", "initialize /cache 9222", "create " + Page.AbsoluteUri], _runtime.Events);
        Assert.Same(_mixer.Core, _redirection.Core);
        Assert.Same(_clock, _redirection.Clock);
        Assert.Same(_frames, _runtime.Frames);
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
    public void Start_WithoutRedirectedAudio_KeepsChromiumsOwnOutput()
    {
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, null);

        browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0);

        Assert.Equal(["load", "initialize /cache 0", "create " + Page.AbsoluteUri], _runtime.Events);
    }

    [Fact]
    public void Start_BeforeTheMixerStarted_ThrowsBeforeCefInitializes()
    {
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, RedirectedBrowserAudio.Create(_mixer, _redirection));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0));

        Assert.Contains("must start before the browser", error.Message, StringComparison.Ordinal);
        Assert.Equal(["load"], _runtime.Events);
        browser.Pump();
        browser.Shutdown();
        Assert.Equal(["load"], _runtime.Events);
    }

    [Fact]
    public void Start_Twice_Throws()
    {
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, null);
        browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0);

        Assert.Throws<InvalidOperationException>(() => browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0));
    }

    [Fact]
    public void Start_WhenCreationFailsAfterTheBrowserExists_RequestsCloseAndRethrows()
    {
        var failure = new InvalidOperationException("created then failed");
        _runtime.CreateFailure = failure;
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, null);

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0)));

        Assert.Equal("close", _runtime.Events[^1]);
        Assert.True(_runtime.State!.Closing);
        Assert.False(browser.IsClosed);
    }

    [Fact]
    public void Start_WhenNoBrowserWasCreated_ShutsCefDownAndRethrows()
    {
        _runtime.CreateFailure = new InvalidOperationException("CEF did not create the native application browser.");
        _runtime.CreatesBeforeFailing = false;
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, null);

        Assert.Throws<InvalidOperationException>(() => browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0));

        Assert.Equal("shutdown", _runtime.Events[^1]);
        Assert.True(browser.IsClosed);
    }

    [Fact]
    public void BeginFrame_AsksTheLiveBrowserForAFrame_ButNotBeforeItExistsOrWhileItCloses()
    {
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, null);
        browser.BeginFrame();
        browser.Start(Page, 640, 360, _frames, Audio, "/cache", 9222);

        browser.BeginFrame();
        browser.RequestClose();
        browser.BeginFrame();

        Assert.Equal(1, _runtime.Events.Count(name => string.Equals(name, "begin frame", StringComparison.Ordinal)));
        Assert.Equal("close", _runtime.Events[^1]);
    }

    [Fact]
    public void Pump_BeforeStart_DoesNothing()
    {
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, null);

        browser.Pump();
        browser.Shutdown();

        Assert.Empty(_runtime.Events);
    }

    [Fact]
    public void Pump_RunsCefThenDrainsTheMixedAudio_AndRethrowsACallbackFailureOnce()
    {
        _mixer.Start(_clock);
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, RedirectedBrowserAudio.Create(_mixer, _redirection));
        browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0);
        _ = _mixer.Core.Failures.Record(CallbackSites.MixerRender, new AudioDeviceException("device lost"));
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
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, null);
        browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0);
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
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, null);
        browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0);

        browser.Resize(1280, 720);

        Assert.Equal((1280, 720), (_runtime.State!.Width, _runtime.State.Height));
        Assert.Equal("resized", _runtime.Events[^1]);
    }

    [Fact]
    public void Input_ReachesTheLiveBrowser_AndNothingAfterItClosed()
    {
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, null);
        browser.MouseMove(1, 2, false);
        browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0);

        browser.MouseMove(3, 4, true);
        browser.MouseClick(5, 6, 2, true, 2);
        browser.MouseWheel(7, 8, 0, -120);
        _runtime.State!.OnBeforeClose();
        browser.MouseClick(9, 9, 0, false, 1);

        Assert.Equal(["move 3,4 True", "click 5,6 2 True 2", "wheel 7,8 0,-120"], _runtime.Events.Skip(3));
        Assert.True(_runtime.View!.Disposed);
    }

    [Fact]
    public void Shutdown_BeforeTheBrowserClosed_Throws_ThenShutsCefDownAndFinishesTheAudio()
    {
        _mixer.Start(_clock);
        IPlatformBrowser browser = CefPlatformBrowser.Create(_runtime, RedirectedBrowserAudio.Create(_mixer, _redirection));
        browser.Start(Page, 10, 10, _frames, Audio, "/cache", 0);

        Assert.Throws<InvalidOperationException>(browser.Shutdown);
        browser.RequestClose();
        Assert.Equal("close", _runtime.Events[^1]);
        _runtime.State!.OnBeforeClose();
        browser.Shutdown();
        browser.Shutdown();

        Assert.True(browser.IsClosed);
        Assert.Equal("shutdown", _runtime.Events[^1]);
        Assert.Single(_runtime.Events, entry => string.Equals(entry, "shutdown", StringComparison.Ordinal));
        Assert.True(_audioLog.Stopped);
        Assert.Empty(_audioLog.Errors);
    }
}
