// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A second browser instance beside DENICE's own, with its own <see cref="CefRequestContext"/> (its own cache under the
/// browser's root cache): the embedded browser's shape (Tim's two-instance design). In
/// single-process mode a request context of its own crashed Chromium (spike/browser-display, SpikeDisplay notes); with the
/// page processes outside DENICE it must load and paint while DENICE's own page stays loaded, and close cleanly. Run by
/// each OS's fixture child on its OS main thread, inside the OS's own browser setup.
/// </summary>
internal static class SecondBrowserScenario
{
    /// <summary>The fixture scenario name; each OS's fixture child adds its graphics prefix where it has one.</summary>
    internal const string Name = "second-browser";

    private const string MainPage = "<html><body style='margin:0;background:#103'><p style='color:white'>Denice's own page</p></body></html>";
    private const string SecondPage = "<html><body style='margin:0;background:#310'><p style='color:white'>Second instance</p>"
        + "<script>document.title='second:script ran';</script></body></html>";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Runs the scenario with the browser mixer started on <paramref name="speakers"/> (which reach no device), frames
    /// counted and the browser's audio dropped: what each OS's fixture child does around <see cref="Run"/>.
    /// </summary>
    /// <param name="layer">The fixture child's process-wide layer, with the OS's browser host already chosen.</param>
    /// <param name="speakers">The mixer's output, pulling it like a device without reaching one.</param>
    /// <param name="pump">Makes one pump of the browser and of what the OS's main thread must also run.</param>
    /// <param name="clock">The real clock the fixture child runs on, from its real-time fixture.</param>
    /// <param name="output">The fixture's working directory.</param>
    /// <param name="stage">Writes a progress marker.</param>
    internal static void RunOnSilentMixer(TestLayer layer, IMixerOutput speakers, Func<IPlatformBrowser, Action> pump, TimeProvider clock, string output, Action<string> stage)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(pump);
        var frames = new FrameLog();
        _ = layer.Use(speakers).Use(RecordingFrameSink.Create(frames)).Use(DelegatingAudioSink.Silent());
        using BrowserMixer mixer = ServiceLookup.Get<BrowserMixer>();
        mixer.Start(clock);
        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();
        Run(browser, pump(browser), clock, Path.Combine(output, "second-browser-cache"), stage);
        stage($"DENICE's own browser handed over {frames.Frames} frames");
    }

    /// <summary>
    /// Starts DENICE's browser, then the second instance in its own request context, and checks both while they run;
    /// throws on any failed expectation. The caller has put the OS's frame sink, audio and graphics on the layer.
    /// </summary>
    /// <param name="browser">DENICE's browser, not started yet.</param>
    /// <param name="pump">One pump of the browser and of what the OS's main thread must also run.</param>
    /// <param name="clock">The real clock the fixture child runs on.</param>
    /// <param name="cache">The browser's root cache folder.</param>
    /// <param name="stage">Writes a progress marker.</param>
    internal static void Run(IPlatformBrowser browser, Action pump, TimeProvider clock, string cache, Action<string> stage)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(pump);
        ArgumentNullException.ThrowIfNull(stage);
        var second = new SecondClient();
        try
        {
            browser.Start(new Uri("data:text/html," + Uri.EscapeDataString(MainPage)), 400, 200, cache, 0, gpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess);
            BrowserAudioScenario.PumpUntil(pump, clock, Limit, () => browser.IsReady);
            Assert.True(browser.IsReady, $"DENICE's own page did not load: {browser.LastLoadError}");
            stage("DENICE's own page loaded");

            // Its own context: a cache folder of its own under the root cache, as CEF requires.
            using CefRequestContext context = CefRequestContext.CreateContext(new CefRequestContextSettings { CachePath = Path.Combine(cache, "second-instance") }, null!);
            Assert.False(context.IsGlobal, "The second instance must not use the global request context.");
            Assert.False(context.IsSame(CefRequestContext.GetGlobalContext()), "The second instance's request context must be its own.");
            var window = CefWindowInfo.Create();
            window.SetAsWindowless(nint.Zero, true);
            window.RuntimeStyle = CefRuntimeStyle.Alloy;
            CefBrowserHost.CreateBrowser(window, second, new CefBrowserSettings { WindowlessFrameRate = 30 }, "data:text/html," + Uri.EscapeDataString(SecondPage), null, context);
            stage("second instance requested in its own request context");

            BrowserAudioScenario.PumpUntil(pump, clock, Limit, () => second.Failure is not null || (second.Loaded && second.Paints > 0 && second.Title is not null));
            Assert.Null(second.Failure);
            Assert.True(second.Loaded, "The second instance's page did not load.");
            Assert.True(second.Paints > 0, "The second instance painted no frame.");
            Assert.Equal("second:script ran", second.Title);
            stage($"second instance loaded, ran its script and painted {second.Paints} frames");

            Assert.True(browser.IsReady, $"DENICE's own page must stay loaded beside the second instance: {browser.LastLoadError}");
            Assert.Null(browser.LastLoadError);
        }
        finally
        {
            if (second.Browser is { } opened)
            {
                opened.GetHost().CloseBrowser(true);
                BrowserAudioScenario.PumpUntil(pump, clock, Limit, () => second.Closed);
            }

            BrowserAudioScenario.Close(browser, pump, clock);
        }

        Assert.True(second.Closed, "The second instance did not close.");
        Assert.Null(second.Failure);
        stage("both instances closed; CEF shut down");
    }

    /// <summary>The second instance's client: what it loaded and painted, its title, its close, and any failure.</summary>
    private sealed class SecondClient : CefClient
    {
        private readonly Painter _painter;
        private readonly Loads _loads;
        private readonly Life _life;
        private readonly Titles _titles;
        private readonly Ends _ends;

        internal SecondClient()
        {
            _painter = new Painter(this);
            _loads = new Loads(this);
            _life = new Life(this);
            _titles = new Titles(this);
            _ends = new Ends(this);
        }

        internal CefBrowser? Browser { get; set; }

        internal bool Loaded { get; set; }

        internal int Paints { get; set; }

        internal string? Title { get; set; }

        internal bool Closed { get; set; }

        internal string? Failure { get; set; }

        protected override CefRenderHandler GetRenderHandler() => _painter;

        protected override CefLoadHandler GetLoadHandler() => _loads;

        protected override CefLifeSpanHandler GetLifeSpanHandler() => _life;

        protected override CefDisplayHandler GetDisplayHandler() => _titles;

        protected override CefRequestHandler GetRequestHandler() => _ends;
    }

    private sealed class Painter(SecondClient client) : CefRenderHandler
    {
        protected override CefAccessibilityHandler GetAccessibilityHandler() => null!;

        protected override void GetViewRect(CefBrowser browser, out CefRectangle rect) => rect = new CefRectangle(0, 0, 320, 200);

        protected override bool GetScreenInfo(CefBrowser browser, CefScreenInfo screenInfo) => false;

        protected override void OnPopupSize(CefBrowser browser, CefRectangle rect)
        {
        }

        protected override void OnPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, nint buffer, int width, int height) => client.Paints++;

        protected override void OnAcceleratedPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, CefAcceleratedPaintInfo info) => client.Paints++;

        protected override void OnScrollOffsetChanged(CefBrowser browser, double x, double y)
        {
        }

        protected override void OnImeCompositionRangeChanged(CefBrowser browser, CefRange selectedRange, CefRectangle[] characterBounds)
        {
        }
    }

    private sealed class Loads(SecondClient client) : CefLoadHandler
    {
        protected override void OnLoadEnd(CefBrowser browser, CefFrame frame, int httpStatusCode)
        {
            if (frame.IsMain)
            {
                client.Loaded = true;
            }
        }

        protected override void OnLoadError(CefBrowser browser, CefFrame frame, CefErrorCode errorCode, string errorText, string failedUrl)
        {
            if (frame.IsMain && errorCode != CefErrorCode.Aborted)
            {
                client.Failure = $"The second instance's page failed to load: {errorText} ({errorCode}).";
            }
        }
    }

    private sealed class Life(SecondClient client) : CefLifeSpanHandler
    {
        protected override void OnAfterCreated(CefBrowser browser) => client.Browser = browser;

        protected override void OnBeforeClose(CefBrowser browser) => client.Closed = true;
    }

    private sealed class Titles(SecondClient client) : CefDisplayHandler
    {
        protected override void OnTitleChange(CefBrowser browser, string title)
        {
            if (title.StartsWith("second:", StringComparison.Ordinal))
            {
                client.Title = title;
            }
        }
    }

    private sealed class Ends(SecondClient client) : CefRequestHandler
    {
        protected override CefResourceRequestHandler GetResourceRequestHandler(CefBrowser browser, CefFrame frame, CefRequest request, bool isNavigation, bool isDownload, string requestInitiator, ref bool disableDefaultHandling) => null!;

        protected override void OnRenderProcessTerminated(CefBrowser browser, CefTerminationStatus status, int error_code, string error) =>
            client.Failure = $"The second instance's page process ended: {status}, exit code {error_code} ({error}).";
    }
}
