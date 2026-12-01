// Copyright (c) Denice.ai. All rights reserved.

using Xilium.CefGlue;

namespace Denice.Desktop.Browser;

/// <summary>
/// The CEF runtime over CefGlue, with the OS's part from its <see cref="IChromiumHost"/>. Its handlers are shells: each CEF
/// callback becomes one call on the <see cref="BrowserState"/>, where the browser's rules live and are tested.
/// </summary>
internal sealed class CefChromiumRuntime : IChromiumRuntime
{
    private readonly IChromiumHost _host;
    private readonly ICefRuntimeLoader _loader;
    private readonly Application _application;
    private Client? _client;

    private CefChromiumRuntime(IChromiumHost host, IPageSpeech speech, ICefRuntimeLoader loader)
    {
        _host = host;
        _loader = loader;
        _application = new Application(host, speech);
    }

    /// <inheritdoc />
    public void Load() => _loader.Load();

    /// <inheritdoc />
    public void Initialize(string cachePath, int debugPort)
    {
        cachePath = Spike.SpikeTabs.Current?.CacheRoot ?? cachePath;
        Directory.CreateDirectory(cachePath);
        var settings = new CefSettings
        {
            RootCachePath = cachePath,
            RemoteDebuggingPort = debugPort,
            LogFile = Path.Combine(cachePath, "chromium.log"),
            LogSeverity = debugPort > 0 ? CefLogSeverity.Verbose : CefLogSeverity.Warning,
            NoSandbox = true,
            WindowlessRenderingEnabled = true,
            MultiThreadedMessageLoop = false,
            ExternalMessagePump = true,
            BackgroundColor = new CefColor(0, 0, 0, 0),
            ResourcesDirPath = CefRuntimeLocator.GetResourceDirPath(),
        };
        _host.ConfigureSettings(settings);
        if (Spike.SpikeTabs.Current is { } spike)
        {
            settings.PersistSessionCookies = true;
            spike.SetRootCache(cachePath);
        }

        CefRuntime.Initialize(new CefMainArgs(["denice"]), settings, _application, nint.Zero);
    }

    /// <inheritdoc />
    public void CreateBrowser(Uri url, BrowserState state, IPlatformBrowserFrameSink frames, IPlatformBrowserAudioSink audio)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(state);
        _client = new Client(_host, state, frames, audio);
        Spike.SpikeTabs.Current?.Attach(_host);
        var window = CefWindowInfo.Create();
        window.SetAsWindowless(nint.Zero, true);
        window.SharedTextureEnabled = true;
        window.RuntimeStyle = CefRuntimeStyle.Alloy;
        var settings = new CefBrowserSettings
        {
            WindowlessFrameRate = 60,
            BackgroundColor = new CefColor(0, 0, 0, 0),
        };

        CefBrowser? created = null;
        try
        {
            created = CefBrowserHost.CreateBrowserSync(window, _client, settings, url.AbsoluteUri)
                ?? throw new InvalidOperationException("CEF did not create the native application browser.");
            if (state.Browser is null)
            {
                state.OnAfterCreated(new View(created));
                created = null;
            }
            else if (state.Browser is View { Browser: var live } && ReferenceEquals(created, live))
            {
                created = null;
            }
        }
        finally
        {
            // OnAfterCreated retains its wrapper; release any independent synchronous result.
            created?.Dispose();
        }
    }

    /// <inheritdoc />
    public void DoMessageLoopWork() => CefRuntime.DoMessageLoopWork();

    /// <inheritdoc />
    public void Shutdown()
    {
        CefRuntime.Shutdown();
        GC.KeepAlive(_client);
        GC.KeepAlive(_application);
        _client = null;
    }

    /// <summary>Creates the runtime over the OS's CEF host.</summary>
    /// <param name="host">The OS's CEF runtime, settings, switches and frame transport.</param>
    /// <param name="speech">The run's page speech, whose extension CEF loads while it is started.</param>
    /// <returns>The runtime.</returns>
    internal static IChromiumRuntime Create(IChromiumHost host, IPageSpeech speech)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(speech);
        return new CefChromiumRuntime(host, speech, CefRuntimeLoader.Instance);
    }

    /// <summary>The live CEF browser.</summary>
    /// <param name="browser">The CEF browser wrapper CEF handed over.</param>
    private sealed class View(CefBrowser browser) : IBrowserView
    {
        internal CefBrowser Browser => browser;

        public void LoadUrl(string url) => browser.GetMainFrame().LoadUrl(url);

        public void WasResized() => browser.GetHost().WasResized();

        public void Close() => browser.GetHost().CloseBrowser(true);

        public void MouseMove(int x, int y, bool leave) => browser.GetHost().SendMouseMoveEvent(new CefMouseEvent(x, y, CefEventFlags.None), leave);

        public void MouseClick(int x, int y, int button, bool mouseUp, int clickCount) => browser.GetHost().SendMouseClickEvent(new CefMouseEvent(x, y, CefEventFlags.None), (CefMouseButtonType)button, mouseUp, clickCount);

        public void MouseWheel(int x, int y, int deltaX, int deltaY) => browser.GetHost().SendMouseWheelEvent(new CefMouseEvent(x, y, CefEventFlags.None), deltaX, deltaY);

        public void Dispose() => browser.Dispose();
    }

    private sealed class Application(IChromiumHost host, IPageSpeech speech) : CefApp
    {
        protected override void OnBeforeCommandLineProcessing(string processType, CefCommandLine commandLine)
        {
            commandLine.AppendSwitch("single-process");
            commandLine.AppendSwitch("in-process-gpu");
            commandLine.AppendSwitch("disable-gpu-sandbox");
            if (speech.ExtensionDirectory is { } extension)
            {
                // Page speech: the bundled speech extension is the only speech engine. The disabled feature keeps
                // --load-extension honoured should this build gate it.
                commandLine.AppendSwitch("load-extension", extension);
                commandLine.AppendSwitch("disable-features", "DisableLoadExtensionCommandLineSwitch");
            }

            host.ConfigureCommandLine(commandLine);
        }
    }

    private sealed class Client : CefClient
    {
        private readonly Renderer _renderer;
        private readonly Lifetime _lifetime;
        private readonly CefAudioHandler? _audio;
        private readonly Loading _loading;

        internal Client(IChromiumHost host, BrowserState state, IPlatformBrowserFrameSink frames, IPlatformBrowserAudioSink audio)
        {
            _renderer = new Renderer(host, state, frames);
            _lifetime = new Lifetime(state);
            _audio = host.CreateAudioHandler(ContainedAudioSink.Create(state, audio));
            _loading = new Loading(state);
        }

        protected override CefRenderHandler GetRenderHandler() => _renderer;

        protected override CefLifeSpanHandler GetLifeSpanHandler() => _lifetime;

        protected override CefAudioHandler GetAudioHandler() => _audio!;

        protected override CefLoadHandler GetLoadHandler() => _loading;

        protected override CefDisplayHandler GetDisplayHandler() => SpikeDisplay.Instance;
    }

    /// <summary>SPIKE: the main page's console carries its host commands ("SPIKE {json}").</summary>
    private sealed class SpikeDisplay : CefDisplayHandler
    {
        internal static readonly SpikeDisplay Instance = new();

        protected override bool OnConsoleMessage(CefBrowser browser, CefLogSeverity level, string message, string source, int line) =>
            Spike.SpikeTabs.Current?.OnMainConsole(message) ?? false;
    }

    private sealed class Lifetime(BrowserState state) : CefLifeSpanHandler
    {
        protected override void OnAfterCreated(CefBrowser browser)
        {
            if (Spike.SpikeTabs.Current is { } spike)
            {
                spike.Main = browser;
            }

            state.OnAfterCreated(new View(browser));
        }

        protected override void OnBeforeClose(CefBrowser browser) => state.OnBeforeClose();
    }

    private sealed class Loading(BrowserState state) : CefLoadHandler
    {
        protected override void OnLoadStart(CefBrowser browser, CefFrame frame, CefTransitionType transitionType) => state.OnLoadStart(frame.IsMain);

        protected override void OnLoadEnd(CefBrowser browser, CefFrame frame, int httpStatusCode)
        {
            if (frame.IsMain)
            {
                state.OnLoadEnd(true, frame.Url, httpStatusCode);
            }
        }

        protected override void OnLoadError(CefBrowser browser, CefFrame frame, CefErrorCode errorCode, string errorText, string failedUrl) =>
            state.OnLoadError(frame.IsMain, errorCode == CefErrorCode.Aborted, errorText, (int)errorCode, failedUrl);
    }

    private sealed class Renderer(IChromiumHost host, BrowserState state, IPlatformBrowserFrameSink sink) : CefRenderHandler
    {
        protected override CefAccessibilityHandler GetAccessibilityHandler() => null!;

        protected override void GetViewRect(CefBrowser browser, out CefRectangle rect) => rect = new CefRectangle(0, 0, state.Width, state.Height);

        protected override bool GetScreenInfo(CefBrowser browser, CefScreenInfo screenInfo) => false;

        protected override void OnPopupShow(CefBrowser browser, bool show) => state.OnPopupShow(sink, show);

        protected override void OnPopupSize(CefBrowser browser, CefRectangle rect) => state.OnPopupSize(sink, rect.X, rect.Y, rect.Width, rect.Height);

        protected override void OnPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, nint buffer, int width, int height) => state.OnCpuPaint();

        protected override void OnAcceleratedPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, CefAcceleratedPaintInfo info)
        {
            if (!state.Closing)
            {
                state.Contain(static frame => frame.Host.ForwardFrame(frame.Sink, frame.Type, frame.Info), (Host: host, Sink: sink, Type: type, Info: info));
            }
        }

        protected override void OnScrollOffsetChanged(CefBrowser browser, double x, double y)
        {
        }

        protected override void OnImeCompositionRangeChanged(CefBrowser browser, CefRange selectedRange, CefRectangle[] characterBounds)
        {
        }
    }
}
