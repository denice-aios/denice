// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Xilium.CefGlue;

namespace Denice.Desktop.Browser;

/// <summary>
/// The CEF runtime over CefGlue, with the OS's part from its registered <see cref="IChromiumHost"/>. Its handlers are
/// shells: each CEF callback becomes one call on the <see cref="BrowserState"/>, where the browser's rules live and are
/// tested; the services a callback needs (the OS's host, the page speech, the desktop's frame sink) are got when it runs.
/// </summary>
internal sealed class CefChromiumRuntime : IChromiumRuntime
{
    /// <summary>
    /// The most message loop runs one pump makes while CEF keeps asking for immediate work, so a pump always returns to the
    /// frame loop.
    /// </summary>
    private const int MaxImmediateRuns = 8;

    private readonly WorkRequests _work = new();
    private readonly Application _application;
    private Client? _client;

    /// <summary>
    /// Initializes a new instance of the <see cref="CefChromiumRuntime"/> class: the process's one, made only in the
    /// assembly's Register method.
    /// </summary>
    internal CefChromiumRuntime() => _application = new Application(_work);

    /// <inheritdoc />
    public void Load() => ServiceLookup.Get<ICefRuntimeLoader>().Load();

    /// <inheritdoc />
    public void Initialize(string cachePath, int debugPort)
    {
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
        ServiceLookup.Get<IChromiumHost>().ConfigureSettings(settings);
        CefRuntime.Initialize(new CefMainArgs(["denice"]), settings, _application, nint.Zero);
    }

    /// <inheritdoc />
    public void CreateBrowser(Uri url, BrowserState state)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(state);
        _client = new Client(state);
        var window = CefWindowInfo.Create();
        window.SetAsWindowless(nint.Zero, true);
        window.SharedTextureEnabled = true;

        // The desktop's frame clock asks for every frame (IBrowserView.BeginFrame), so the page's animations advance on
        // the same ticks the window presents and the page reports its orb slot.
        window.ExternalBeginFrameEnabled = true;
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
                state.OnAfterCreated(new BrowserHandle(created));
                created = null;
            }
            else if (ReferenceEquals(created, state.Browser.Browser))
            {
                created = null;
            }
        }
        finally
        {
            // OnAfterCreated retains its handle; release any independent synchronous result.
            created?.Dispose();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// CEF asks for its work through OnScheduleMessagePumpWork (external message pump). A request for immediate work runs
    /// again in this pump, so a frame's steps across Chromium's threads follow each other within one pump instead of one per
    /// frame loop iteration; delayed work runs on the next pump.
    /// </remarks>
    public void DoMessageLoopWork()
    {
        _ = _work.TakeImmediate();
        CefRuntime.DoMessageLoopWork();
        for (int run = 1; run < MaxImmediateRuns && _work.TakeImmediate(); run++)
        {
            CefRuntime.DoMessageLoopWork();
        }
    }

    /// <inheritdoc />
    public void Shutdown()
    {
        CefRuntime.Shutdown();
        GC.KeepAlive(_client);
        GC.KeepAlive(_application);
        _client = null;
    }

    /// <summary>
    /// The value of the browser's one <c>--disable-features</c> switch, or null for none: Chromium keeps only the last
    /// switch of a name, so the shared feature and the OS's go in one comma-separated list.
    /// </summary>
    /// <param name="loadsExtension">Whether the page speech extension is loaded: then
    /// <c>DisableLoadExtensionCommandLineSwitch</c> keeps <c>--load-extension</c> honoured should this build gate it.</param>
    /// <param name="hostFeatures">The OS's disabled features (<see cref="IChromiumHost.DisabledFeatures"/>).</param>
    /// <returns>The switch value, or null.</returns>
    internal static string? DisabledFeatures(bool loadsExtension, IReadOnlyList<string> hostFeatures)
    {
        ArgumentNullException.ThrowIfNull(hostFeatures);
        IEnumerable<string> features = loadsExtension ? hostFeatures.Prepend("DisableLoadExtensionCommandLineSwitch") : hostFeatures;
        string value = string.Join(',', features);
        return value.Length == 0 ? null : value;
    }

    /// <summary>CEF's requests for immediate main-thread work, made from any thread and taken by the pump.</summary>
    private sealed class WorkRequests
    {
        private int _immediate;

        internal void RequestImmediate() => Volatile.Write(ref _immediate, 1);

        internal bool TakeImmediate() => Interlocked.Exchange(ref _immediate, 0) == 1;
    }

    private sealed class Application(WorkRequests work) : CefApp
    {
        private readonly Pumping _pumping = new(work);

        protected override CefBrowserProcessHandler GetBrowserProcessHandler() => _pumping;

        protected override void OnBeforeCommandLineProcessing(string processType, CefCommandLine commandLine)
        {
            commandLine.AppendSwitch("single-process");
            commandLine.AppendSwitch("in-process-gpu");
            commandLine.AppendSwitch("disable-gpu-sandbox");
            string? extension = ServiceLookup.Get<IPageSpeech>().ExtensionDirectory;
            if (extension is not null)
            {
                // Page speech: the bundled speech extension is the only speech engine.
                commandLine.AppendSwitch("load-extension", extension);
            }

            IChromiumHost host = ServiceLookup.Get<IChromiumHost>();
            if (DisabledFeatures(extension is not null, host.DisabledFeatures) is { } disabled)
            {
                commandLine.AppendSwitch("disable-features", disabled);
            }

            host.ConfigureCommandLine(commandLine);
        }
    }

    /// <summary>Records CEF's requests for immediate main-thread work for the pump.</summary>
    private sealed class Pumping(WorkRequests work) : CefBrowserProcessHandler
    {
        protected override void OnScheduleMessagePumpWork(long delayMs)
        {
            if (delayMs <= 0)
            {
                work.RequestImmediate();
            }
        }
    }

    private sealed class Client : CefClient
    {
        private readonly Renderer _renderer;
        private readonly Lifetime _lifetime;
        private readonly CefAudioHandler? _audio;
        private readonly Loading _loading;
        private readonly Display _display;

        internal Client(BrowserState state)
        {
            _renderer = new Renderer(state);
            _lifetime = new Lifetime(state);
            _audio = ServiceLookup.Get<IChromiumHost>().CreateAudioHandler(ServiceLookup.Get<ContainedAudioSinkMaker>()(state));
            _loading = new Loading(state);
            _display = new Display(state);
        }

        protected override CefRenderHandler GetRenderHandler() => _renderer;

        protected override CefLifeSpanHandler GetLifeSpanHandler() => _lifetime;

        protected override CefAudioHandler GetAudioHandler() => _audio!;

        protected override CefLoadHandler GetLoadHandler() => _loading;

        protected override CefDisplayHandler GetDisplayHandler() => _display;
    }

    private sealed class Display(BrowserState state) : CefDisplayHandler
    {
        protected override bool OnConsoleMessage(CefBrowser browser, CefLogSeverity level, string message, string source, int line) => state.OnConsoleMessage(message);
    }

    private sealed class Lifetime(BrowserState state) : CefLifeSpanHandler
    {
        protected override void OnAfterCreated(CefBrowser browser) => state.OnAfterCreated(new BrowserHandle(browser));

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

    private sealed class Renderer(BrowserState state) : CefRenderHandler
    {
        protected override CefAccessibilityHandler GetAccessibilityHandler() => null!;

        protected override void GetViewRect(CefBrowser browser, out CefRectangle rect) => rect = new CefRectangle(0, 0, state.Width, state.Height);

        protected override bool GetScreenInfo(CefBrowser browser, CefScreenInfo screenInfo) => false;

        protected override void OnPopupShow(CefBrowser browser, bool show) => state.OnPopupShow(ServiceLookup.Get<IPlatformBrowserFrameSink>(), show);

        protected override void OnPopupSize(CefBrowser browser, CefRectangle rect) => state.OnPopupSize(ServiceLookup.Get<IPlatformBrowserFrameSink>(), rect.X, rect.Y, rect.Width, rect.Height);

        protected override void OnPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, nint buffer, int width, int height) => state.OnCpuPaint();

        protected override void OnAcceleratedPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, CefAcceleratedPaintInfo info)
        {
            if (!state.Closing)
            {
                state.Contain(static frame => ServiceLookup.Get<IChromiumHost>().ForwardFrame(ServiceLookup.Get<IPlatformBrowserFrameSink>(), frame.Type, frame.Info), (Type: type, Info: info));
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
