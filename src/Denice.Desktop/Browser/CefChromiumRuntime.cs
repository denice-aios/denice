// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Native;
using Denice.Desktop.Settings;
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
    private readonly GraphicsPlacement _graphics = new();
    private readonly Application _application;
    private Client? _client;

    /// <summary>
    /// Initializes a new instance of the <see cref="CefChromiumRuntime"/> class: the process's one, made only in the
    /// assembly's Register method.
    /// </summary>
    internal CefChromiumRuntime() => _application = new Application(_work, _graphics);

    /// <inheritdoc />
    /// <remarks>
    /// Finds the deployed native CEF library (<see cref="CefRuntimeLocator"/>) and has its owner, <see cref="ICefRuntimeLoader"/>,
    /// load it and bind the CEF binding to it. Writes how long the load took to the run output as
    /// <c>browser load ms=&lt;elapsed&gt;</c>: the native library's load and the binding's. Started by the entry for the
    /// <c>gui</c> command, the library is already loaded (the entry preloads it, running its static initializers), so this
    /// finds that image; without the preload it includes the initializers. It is not an event of the start's timeline.
    /// </remarks>
    public void Load()
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long started = clock.GetTimestamp();
        string library = CefRuntimeLocator.FindLibrary() ?? throw new InvalidOperationException("The CEF native library was not deployed.");
        ServiceLookup.Get<ICefRuntimeLoader>().Load(library);
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"browser load ms={clock.GetElapsedTime(started).TotalMilliseconds:F0}"));
    }

    /// <inheritdoc />
    public void Initialize(string? graphicsAnnounce)
    {
        _graphics.Announce = graphicsAnnounce;
        string cachePath = ServiceLookup.Get<IBrowserCachePath>().CachePath();
        int debugPort = ServiceLookup.Get<ISettings>().Read(BrowserSettings.DebugPort);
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
    /// The switches DENICE gives Chromium's command line on every OS, in order, before the OS's host adds its own
    /// (<see cref="IChromiumHost.ConfigureCommandLine"/>). A switch with no value is a flag.
    /// </summary>
    /// <param name="graphicsInProcess">Whether Chromium's graphics run inside this process (no announcement).</param>
    /// <param name="speechExtension">The bundled speech extension's folder, or <see langword="null"/> when there is none.</param>
    /// <returns>The switches.</returns>
    internal static IReadOnlyList<CommandLineSwitch> CommandLineSwitches(bool graphicsInProcess, string? speechExtension)
    {
        // The web page (renderer) processes and the web engine's graphics (GPU) process run outside DENICE, started and
        // managed by CEF from the browser helper (Initialize), so a crash of either cannot bring DENICE down (Tim,
        // 2026-12-08: "THE PUROSE OF ALL OF TH*IS FUCKNG WORK IS TO TAKE GRAPHICS OUT OF DENICE SO THIS GOD DMAN CRASH
        // WILL STOP FUCKING B$RINGING US DOWN"). The graphics process always runs as its own process; the explicit in-process switch
        // generation is kept for its direct tests.
        // Sound and network stay inside: the audio service in this process (Chromium's default is out of process on
        // Windows, macOS and Linux) and the network service in this process. Web page notifications are off, so the
        // macOS Alerts helper is never used ("THEIR presence is not an authorization of their use").
        List<CommandLineSwitch> switches = [];
        if (graphicsInProcess)
        {
            switches.Add(new("in-process-gpu", null));
        }

        switches.Add(new("disable-gpu-sandbox", null));
        switches.Add(new("enable-features", "NetworkServiceInProcess2"));
        switches.Add(new("disable-notifications", null));

        // Chrome's AI page-content extraction is off (#250): Gemini in Chrome's contextual cueing, created when either
        // feature below is on (chrome/browser/glic/suggestions/contextual_cueing_service_factory.cc; both follow the Glic
        // feature, on by default on Windows and macOS, unless set), watches page content extraction, which then reads
        // every loaded page on the renderer's main thread about a second after it settles. That read froze the page for
        // 1.9 s mid orb slide on a Windows GPU run.
        List<string> disabled = ["AudioServiceOutOfProcess", "ContextualCueing", "GlicZeroStateSuggestions"];
        if (speechExtension is not null)
        {
            // Page speech: the bundled speech extension is the only speech engine. The disabled feature keeps
            // --load-extension honoured should this build gate it.
            switches.Add(new("load-extension", speechExtension));
            disabled.Add("DisableLoadExtensionCommandLineSwitch");
        }

        // One disable-features switch: a second one would replace the first.
        switches.Add(new("disable-features", string.Join(',', disabled)));
        return switches;
    }

    /// <summary>One switch on Chromium's command line: its name, and its value or <see langword="null"/> for a flag.</summary>
    /// <param name="Name">The switch's name, without the leading dashes.</param>
    /// <param name="Value">The switch's value, or <see langword="null"/> for a flag.</param>
    internal sealed record CommandLineSwitch(string Name, string? Value);

    /// <summary>CEF's requests for immediate main-thread work, made from any thread and taken by the pump.</summary>
    private sealed class WorkRequests
    {
        private int _immediate;

        internal void RequestImmediate() => Volatile.Write(ref _immediate, 1);

        internal bool TakeImmediate() => Interlocked.Exchange(ref _immediate, 0) == 1;
    }

    /// <summary>
    /// Where Chromium's graphics run, set before CEF initializes: inside this process (no announcement), or as their own
    /// process, each started with the announcement switch.
    /// </summary>
    private sealed class GraphicsPlacement
    {
        internal string? Announce { get; set; }
    }

    private sealed class Application(WorkRequests work, GraphicsPlacement graphics) : CefApp
    {
        private readonly Pumping _pumping = new(work, graphics);

        protected override CefBrowserProcessHandler GetBrowserProcessHandler() => _pumping;

        protected override void OnBeforeCommandLineProcessing(string processType, CefCommandLine commandLine)
        {
            foreach ((string name, string? value) in CommandLineSwitches(graphics.Announce is null, ServiceLookup.Get<IPageSpeech>().ExtensionDirectory))
            {
                if (value is null)
                {
                    commandLine.AppendSwitch(name);
                }
                else
                {
                    commandLine.AppendSwitch(name, value);
                }
            }

            ServiceLookup.Get<IChromiumHost>().ConfigureCommandLine(commandLine);
        }
    }

    /// <summary>
    /// Records CEF's requests for immediate main-thread work for the pump, and gives each graphics process Chromium starts
    /// the switch it announces itself with, when Chromium's graphics run as their own process.
    /// </summary>
    private sealed class Pumping(WorkRequests work, GraphicsPlacement graphics) : CefBrowserProcessHandler
    {
        protected override void OnBeforeChildProcessLaunch(CefCommandLine commandLine)
        {
            if (graphics.Announce is { } announce && string.Equals(commandLine.GetSwitchValue("type"), "gpu-process", StringComparison.Ordinal))
            {
                commandLine.AppendSwitch(GraphicsAnnouncements.Switch, announce);
            }
        }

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
        private readonly CefRenderHandler _renderer;
        private readonly Lifetime _lifetime;
        private readonly CefAudioHandler? _audio;
        private readonly Loading _loading;
        private readonly Display _display;
        private readonly Requests _requests;

        internal Client(BrowserState state)
        {
            _renderer = ServiceLookup.Get<ICefRuntimeLoader>().CreateRenderHandler(new PaintTarget(state));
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
        protected override bool OnConsoleMessage(CefBrowser browser, CefLogSeverity level, string message, string source, int line)
        {
            if (message is not null && message.StartsWith("denice:probe ", StringComparison.Ordinal))
            {
                state.ProbeLine(message["denice:probe ".Length..]);
                return true;
            }

            return state.OnConsoleMessage(message!);
        }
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

    // The render calls of the handler the CEF library's owner makes (ICefRuntimeLoader.CreateRenderHandler), each one call on
    // the browser's state.
    private sealed class PaintTarget(BrowserState state) : ICefPaintTarget
    {
        public CefRectangle GetViewRect() => new(0, 0, state.Width, state.Height);

        public void OnPopupShow(bool show) => state.OnPopupShow(ServiceLookup.Get<IPlatformBrowserFrameSink>(), show);

        public void OnPopupSize(CefRectangle rect) => state.OnPopupSize(ServiceLookup.Get<IPlatformBrowserFrameSink>(), rect.X, rect.Y, rect.Width, rect.Height);

        public void OnPaint(CefPaintElementType type, int width, int height) => state.OnCpuPaint();

        public void OnAcceleratedPaint(CefPaintElementType type, CefAcceleratedPaintInfo info)
        {
            state.OnPaint();
            if (!state.Closing)
            {
                state.Contain(static frame => ServiceLookup.Get<IChromiumHost>().ForwardFrame(ServiceLookup.Get<IPlatformBrowserFrameSink>(), frame.Type, frame.Info), (Type: type, Info: info));
            }
        }
    }
}
