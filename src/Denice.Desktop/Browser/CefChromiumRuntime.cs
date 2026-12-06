// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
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
        IChromiumHost host = ServiceLookup.Get<IChromiumHost>();
        host.ConfigureSettings(settings);

        // CEF starts the browser's page processes from the browser helper beside CEF (eng/loader-protocol.json,
        // browser.helper), never from DENICE's own programs.
        settings.BrowserSubprocessPath = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), host.BrowserHelper);
        CefRuntime.Initialize(new CefMainArgs(["denice"]), settings, _application, nint.Zero);

        // THROWAWAY (probe/capture-origin): Chromium's trace from here until just before CefShutdown.
        if (ProbeTraceFile() is not null)
        {
            CaptureProbeLog.Add("BeginTracing " + CefRuntime.BeginTracing("gpu.capture,viz,cef", null!).ToString());
        }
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
        if (ProbeTraceFile() is { } trace)
        {
            var done = new TraceWritten();
            CaptureProbeLog.Add("EndTracing " + CefRuntime.EndTracing(trace, done).ToString());
            TimeProvider clock = ServiceLookup.Get<TimeProvider>();
            long started = clock.GetTimestamp();
            while (!done.Finished && clock.GetElapsedTime(started) < TimeSpan.FromSeconds(20))
            {
                CefRuntime.DoMessageLoopWork();
                Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
            }

            CaptureProbeLog.Add("EndTracing written " + done.Finished.ToString());
        }

        CaptureProbeLog.Add("CefShutdown call");
        CaptureProbeLog.Flush();
        CefRuntime.Shutdown();
        CaptureProbeLog.Add("CefShutdown returned");
        CaptureProbeLog.Flush();
        GC.KeepAlive(_client);
        GC.KeepAlive(_application);
        _client = null;
    }

    /// <summary>CEF's requests for immediate main-thread work, made from any thread and taken by the pump.</summary>
    private static string? ProbeTraceFile() =>
        ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_PROBE_TRACE_FILE") is { Length: > 0 } trace ? trace : null;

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
            // The minimal multi-process browser (Tim, 2026-12-05: "Okay then I approve the minimal switch."): only the web
            // page (renderer) processes run outside DENICE, started and managed by CEF from the browser helper
            // (Initialize). Graphics, sound and network stay inside: the GPU process runs in this process, the audio
            // service in this process (Chromium's default is out of process on Windows, macOS and Linux), and the network
            // service in this process. Web page notifications are off, so the macOS Alerts helper is never used
            // ("THEIR presence is not an authorization of their use"). Anything else moves out of DENICE only to solve a
            // proven problem, with its own approval.
            commandLine.AppendSwitch("in-process-gpu");
            commandLine.AppendSwitch("disable-gpu-sandbox");

            commandLine.AppendSwitch("enable-features", "NetworkServiceInProcess2");
            commandLine.AppendSwitch("disable-notifications");
            List<string> disabled = ["AudioServiceOutOfProcess"];
            if (ServiceLookup.Get<IPageSpeech>().ExtensionDirectory is { } extension)
            {
                // Page speech: the bundled speech extension is the only speech engine. The disabled feature keeps
                // --load-extension honoured should this build gate it.
                commandLine.AppendSwitch("load-extension", extension);
                disabled.Add("DisableLoadExtensionCommandLineSwitch");
            }

            // One disable-features switch: a second one would replace the first.
            commandLine.AppendSwitch("disable-features", string.Join(',', disabled));
            ServiceLookup.Get<IChromiumHost>().ConfigureCommandLine(commandLine);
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
        private readonly Requests _requests;

        internal Client(BrowserState state)
        {
            _renderer = new Renderer(state);
            _lifetime = new Lifetime(state);
            _audio = ServiceLookup.Get<IChromiumHost>().CreateAudioHandler(ServiceLookup.Get<ContainedAudioSinkMaker>()(state));
            _loading = new Loading(state);
            _display = new Display(state);
            _requests = new Requests(state);
        }

        protected override CefRenderHandler GetRenderHandler() => _renderer;

        protected override CefLifeSpanHandler GetLifeSpanHandler() => _lifetime;

        protected override CefAudioHandler GetAudioHandler() => _audio!;

        protected override CefLoadHandler GetLoadHandler() => _loading;

        protected override CefDisplayHandler GetDisplayHandler() => _display;

        protected override CefRequestHandler GetRequestHandler() => _requests;
    }

    private sealed class Requests(BrowserState state) : CefRequestHandler
    {
        // No resource handling of its own: CEF's default handling for every request.
        protected override CefResourceRequestHandler GetResourceRequestHandler(CefBrowser browser, CefFrame frame, CefRequest request, bool isNavigation, bool isDownload, string requestInitiator, ref bool disableDefaultHandling) => null!;

        protected override void OnRenderProcessTerminated(CefBrowser browser, CefTerminationStatus status, int error_code, string error) =>
            state.OnPageProcessEnded(status.ToString(), error_code, error);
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

    private sealed class TraceWritten : CefEndTracingCallback
    {
        internal bool Finished { get; private set; }

        protected override void OnEndTracingComplete(string tracingFile) => Finished = true;
    }

    private sealed class Renderer(BrowserState state) : CefRenderHandler
    {
        protected override CefAccessibilityHandler GetAccessibilityHandler() => null!;

        protected override void GetViewRect(CefBrowser browser, out CefRectangle rect) => rect = new CefRectangle(0, 0, state.Width, state.Height);

        protected override bool GetScreenInfo(CefBrowser browser, CefScreenInfo screenInfo) => false;

        protected override void OnPopupShow(CefBrowser browser, bool show) => state.OnPopupShow(ServiceLookup.Get<IPlatformBrowserFrameSink>(), show);

        protected override void OnPopupSize(CefBrowser browser, CefRectangle rect) => state.OnPopupSize(ServiceLookup.Get<IPlatformBrowserFrameSink>(), rect.X, rect.Y, rect.Width, rect.Height);

        protected override void OnPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, nint buffer, int width, int height)
        {
            CaptureProbeLog.Add("OnPaint");
            state.OnCpuPaint();
        }

        protected override void OnAcceleratedPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, CefAcceleratedPaintInfo info)
        {
            CaptureProbeLog.Add("OnAcceleratedPaint");
            state.OnPaint();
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
