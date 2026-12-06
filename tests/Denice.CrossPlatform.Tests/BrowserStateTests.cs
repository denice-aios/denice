// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using Denice.TestHelpers;
using SkiaSharp;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The rules CEF's callbacks apply to the browser's state, on every OS: which load results belong to the requested
/// navigation, the orb slot the page reports, the popup layer, CPU paints, and the containment of a managed callback's failure for the main loop.
/// </summary>
public sealed class BrowserStateTests
{
    private static readonly Uri Page = new("http://127.0.0.1:5000/app");
    private readonly BrowserState _state = new();

    [Fact]
    public void TheMainPagesOrbReportSetsTheOrbSlotAndIsConsumed()
    {
        Assert.Null(_state.OrbSlot);

        Assert.True(_state.OnConsoleMessage("denice:orb 374 246.5 276"));

        Assert.Equal(SKRect.Create(374, 246.5f, 276, 276), _state.OrbSlot);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("denice:orb 1 2")]
    [InlineData("denice:orb 1 2 x")]
    [InlineData("denice:orb x 2 3")]
    [InlineData("denice:orb 1 x 3")]
    [InlineData("denice:orb 1 2 -3")]
    [InlineData("denice:orb 1 2 NaN")]
    [InlineData("denice:orb Infinity 2 3")]
    [InlineData("denice:orb 1 -Infinity 3")]
    [InlineData("denice:orb 1 2 3 4")]
    [InlineData(null)]
    public void AnyOtherConsoleMessageIsLeftToChromiumsLogAndKeepsTheLastSlot(string? message)
    {
        Assert.True(_state.OnConsoleMessage("denice:orb 10 20 30"));

        Assert.False(_state.OnConsoleMessage(message!));

        Assert.Equal(SKRect.Create(10, 20, 30, 30), _state.OrbSlot);
    }

    [Fact]
    public void TheMainPagesMotionReportSetsTheReducedMotionPreferenceAndIsConsumed()
    {
        Assert.Null(_state.ReducedMotion);

        Assert.True(_state.OnConsoleMessage("denice:motion reduce"));
        Assert.True(_state.ReducedMotion);

        Assert.True(_state.OnConsoleMessage("denice:motion full"));
        Assert.False(_state.ReducedMotion);
    }

    [Theory]
    [InlineData("denice:motion")]
    [InlineData("denice:motion ")]
    [InlineData("denice:motion reduced")]
    [InlineData("denice:motion full extra")]
    public void AMalformedMotionReportIsLeftToChromiumsLogAndKeepsTheLastPreference(string message)
    {
        Assert.True(_state.OnConsoleMessage("denice:motion reduce"));

        Assert.False(_state.OnConsoleMessage(message));

        Assert.True(_state.ReducedMotion);
    }

    [Fact]
    public void AMainLoadThatStartsAndEndsWithSuccess_IsReady()
    {
        _state.Request(Page);

        _state.OnLoadStart(true);
        _state.OnLoadEnd(true, Page.AbsoluteUri, 200);

        Assert.True(_state.Ready);
        Assert.Null(_state.LoadError);
        Assert.False(_state.Pending);
    }

    [Fact]
    public void ALoadEndBeforeTheRequestedLoadStarted_BelongsToThePreviousDocument()
    {
        _state.Request(Page);

        _state.OnLoadEnd(true, "http://127.0.0.1:5000/old", 200);

        Assert.False(_state.Ready);
        Assert.True(_state.Pending);
    }

    [Fact]
    public void ASubframeNeverChangesTheNavigation()
    {
        _state.Request(Page);
        _state.OnLoadStart(false);
        _state.OnLoadEnd(false, Page.AbsoluteUri, 200);
        _state.OnLoadError(false, aborted: false, "failed", -105, Page.AbsoluteUri);

        Assert.True(_state.Pending);
        Assert.False(_state.Ready);
        Assert.Null(_state.LoadError);
    }

    [Theory]
    [InlineData(199, false)]
    [InlineData(204, true)]
    [InlineData(302, true)]
    [InlineData(404, false)]
    public void AnHttpStatusDecidesReadiness_AndAFailingStatusIsTheLoadError(int status, bool ready)
    {
        _state.Request(Page);
        _state.OnLoadStart(true);

        _state.OnLoadEnd(true, Page.AbsoluteUri, status);

        Assert.Equal(ready, _state.Ready);
        Assert.Equal(ready ? null : $"The application page returned HTTP {status}.", _state.LoadError);
    }

    [Fact]
    public void ABundledDataPageLoadsWithStatusZero()
    {
        _state.Request(new Uri("data:text/html,x"));
        _state.OnLoadStart(true);

        _state.OnLoadEnd(true, "data:text/html,x", 0);

        Assert.True(_state.Ready);
    }

    [Fact]
    public void ALoadErrorKeepsItsReason_ThroughTheLoadEndThatFollows()
    {
        _state.Request(Page);
        _state.OnLoadStart(true);

        _state.OnLoadError(true, aborted: false, "net::ERR_CONNECTION_REFUSED", -102, Page.AbsoluteUri);
        _state.OnLoadEnd(true, Page.AbsoluteUri, 0);

        Assert.False(_state.Ready);
        Assert.Equal("The application page could not load: net::ERR_CONNECTION_REFUSED (-102).", _state.LoadError);
    }

    [Fact]
    public void AnAbortedLoad_IsASupersededNavigationNotAFailure()
    {
        _state.Request(Page);

        _state.OnLoadError(true, aborted: true, "aborted", -3, Page.AbsoluteUri);

        Assert.Null(_state.LoadError);
        Assert.True(_state.Pending);
    }

    [Fact]
    public void BeforeTheRequestedLoadStarts_OnlyItsOwnFailureCounts_IgnoringTheFragment()
    {
        _state.Request(new Uri(Page, "#section"));

        _state.OnLoadError(true, aborted: false, "other", -105, "http://127.0.0.1:5000/old");
        Assert.Null(_state.LoadError);
        _state.OnLoadError(true, aborted: false, "refused", -102, Page.AbsoluteUri + "#other");

        Assert.False(_state.Pending);
        Assert.Equal("The application page could not load: refused (-102).", _state.LoadError);
        Assert.False(_state.IsCurrent("http://127.0.0.1:5000/next"));
    }

    [Fact]
    public void ANewRequestClearsTheLoadError()
    {
        _state.Request(Page);
        _state.OnLoadStart(true);
        _state.OnLoadEnd(true, Page.AbsoluteUri, 500);

        _state.Request(Page);

        Assert.Null(_state.LoadError);
        Assert.True(_state.Pending);
    }

    [Fact]
    public void ThePopupKeepsItsSizeWhileShownAndItsVisibilityWhileResized()
    {
        var sink = new PopupLog();

        _state.OnPopupSize(sink, 1, 2, 30, 40);
        _state.OnPopupShow(sink, true);
        _state.OnPopupSize(sink, 5, 6, 70, 80);
        _state.OnPopupShow(sink, false);

        Assert.Equal(["False 1,2 30x40", "True 1,2 30x40", "True 5,6 70x80", "False 5,6 70x80"], sink.Popups);
        Assert.Null(_state.Failure);
    }

    [Fact]
    public void AFailingCallbackIsKeptForTheMainLoop_AndTakenOnce()
    {
        var sink = new PopupLog { Failure = new InvalidOperationException("sink failed") };

        _state.OnPopupShow(sink, true);

        string? failure = _state.TakeFailure();
        Assert.NotNull(failure);
        Assert.Contains("sink failed", failure, StringComparison.Ordinal);
        Assert.Null(_state.TakeFailure());
    }

    [Fact]
    public void Contain_PassesItsArgument()
    {
        int seen = 0;

        _state.Contain(value => seen = value, 7);

        Assert.Equal(7, seen);
        Assert.Null(_state.Failure);
    }

    [Fact]
    public void ACpuPaintIsAFailure()
    {
        _state.OnCpuPaint();

        Assert.Equal("CEF produced CPU pixels instead of the required GPU buffer.", _state.TakeFailure());
    }

    [Fact]
    public void EveryPaintIsCountedCpuOrGpuAndWhileTheBrowserCloses()
    {
        _state.OnPaint();
        _state.Closing = true;
        _state.OnPaint();
        _state.OnCpuPaint();

        Assert.Equal(3, _state.Paints);
    }

    [Fact]
    public void CloseReleasesTheLiveBrowser()
    {
        var view = new FakeChromiumRuntime.FakeBrowserView([]);
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use<IBrowserView>(view);
        var browser = new BrowserHandle(null);
        _state.OnAfterCreated(browser);
        Assert.Same(browser, _state.Browser);

        _state.OnBeforeClose();
        _state.OnBeforeClose();

        Assert.Null(_state.Browser);
        Assert.Same(browser, Assert.Single(view.Released));
    }

    [Fact]
    public void TheContainedAudioSinkKeepsTheSinksFailureForTheMainLoop()
    {
        var log = new SinkLog();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use(LoggingSink.Create(log));
        var sink = new ContainedAudioSink(_state);

        sink.OnAudioStarted(2, 48000);
        sink.OnAudioPacket([0.5f, 0.25f], 1, 10);
        sink.OnAudioError("capture failed");
        sink.OnAudioStopped();

        Assert.Equal(new AudioFormat(2, 48000), log.Format);
        Assert.Equal(0.5f, Assert.Single(Assert.Single(log.Packets)));
        Assert.Equal(["capture failed"], log.Errors);
        Assert.True(log.Stopped);
        Assert.Null(_state.Failure);
        sink.OnAudioPacket([1f], 2, 20);
        Assert.Contains(nameof(ArgumentOutOfRangeException), _state.TakeFailure(), StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => new ContainedAudioSink(null!));
    }
}
