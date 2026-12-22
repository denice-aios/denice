// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Settings;
using SkiaSharp;

namespace Denice.Desktop.Browser;

/// <summary>
/// Runs stock CEF offscreen in the application's main thread, the same on every OS: the browser's lifecycle over the
/// registered CEF runtime (<see cref="IChromiumRuntime"/>, whose handler shells report into the <see cref="BrowserState"/>),
/// with the OS's part supplied by its registered <see cref="IChromiumHost"/>, its audio redirection and its page speech.
/// </summary>
internal sealed class CefPlatformBrowser : IPlatformBrowser
{
    /// <summary>
    /// The quiet a closed browser's pump must reach before CEF shuts down: this many drain slices in a row with no paint,
    /// six frames in all.
    /// </summary>
    internal const int DrainQuietSlices = 6;

    /// <summary>The most drain slices before CEF shuts down anyway, two seconds in all.</summary>
    internal const int DrainLimitSlices = 120;

    /// <summary>
    /// Probe (probe/gpu-crash-recovery): a visible counter of the page's animation frames, a once-a-second console report
    /// of it (timers run without frames; animation frames only with them), and a report of each pointer move the page gets.
    /// </summary>
    internal const string ProbeScript = """
        (() => { if (window.__deniceProbe) return; window.__deniceProbe = 1;
          const box = document.createElement('div');
          box.style.cssText = 'pointer-events:none;position:fixed;left:8px;top:8px;z-index:2147483647;padding:6px 10px;font:600 22px monospace;color:#fff;background:#c0392b;border-radius:6px';
          document.documentElement.appendChild(box);
          let raf = 0; const tick = () => { raf++; box.textContent = 'page frame ' + raf; requestAnimationFrame(tick); }; requestAnimationFrame(tick);
          let timer = 0; setInterval(() => console.log('denice:probe page timer=' + (++timer) + ' raf=' + raf), 1000);
          addEventListener('mousemove', e => console.log('denice:probe page mouse ' + e.clientX + ' ' + e.clientY));
        })();
        """;

    /// <summary>The page Chromium crashes its graphics process for (content's debug URLs, <c>blink::kChromeUIGpuCrashURL</c>).</summary>
    internal static readonly Uri GpuCrashPage = new("chrome://gpucrash/");

    /// <summary>One drain slice: one pump, then a frame's wait.</summary>
    private static readonly TimeSpan DrainSlice = TimeSpan.FromMilliseconds(1000.0 / 60);

    private readonly BrowserState _state = new();
    private readonly RedirectedBrowserAudio _audio = new();
    private readonly GraphicsStatusWatch _graphics = new();
    private PagePoint? _pointer;
    private bool _initialized;
    private bool _replacing;
    private int _probeAnnounced;
    private long _probeUpAt = -1;
    private int _probePaintsAtUp;
    private bool _probeAwaitingPicture;
    private bool _probeInjected;
    private int _probeMouse;

    /// <summary>
    /// Initializes a new instance of the <see cref="CefPlatformBrowser"/> class: the process's one browser, made only in
    /// the assembly's Register method.
    /// </summary>
    internal CefPlatformBrowser()
    {
    }

    /// <inheritdoc />
    /// <remarks>A browser being replaced after a graphics loss is not closed: a new one opens once the old one has.</remarks>
    public bool IsClosed => _state.Browser is null && !_replacing;

    /// <inheritdoc />
    public bool IsReady => _state.Ready;

    /// <inheritdoc />
    public string? LastLoadError => _state.LoadError;

    /// <inheritdoc />
    public SKRect? OrbSlot => _state.OrbSlot;

    /// <inheritdoc />
    public void Start(Uri url, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (_initialized)
        {
            throw new InvalidOperationException("The browser has already started.");
        }

        IChromiumRuntime runtime = ServiceLookup.Get<IChromiumRuntime>();
        _state.Width = width;
        _state.Height = height;
        _state.ProbeZero = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        _state.Request(url);
        runtime.Load();

        // After CefRuntime.Load and before Initialize: the redirection must be in place before CEF creates any audio stream.
        _audio.Install();
        runtime.Initialize(ServiceLookup.Get<ISettings>().Read(WebEngineSettings.GpuProcess) == GpuProcess.OwnProcess ? ServiceLookup.Get<GraphicsAnnouncements>().Open() : null);
        _initialized = true;
        try
        {
            runtime.CreateBrowser(url, _state);
        }
        catch
        {
            if (IsClosed)
            {
                Shutdown();
            }
            else
            {
                RequestClose();
            }

            throw;
        }
    }

    /// <inheritdoc />
    public void Pump()
    {
        if (!_initialized)
        {
            return;
        }

        PumpCef();
        if (_state.TakeFailure() is { } message)
        {
            throw new InvalidOperationException(message);
        }

        ReplaceAfterGraphicsLoss();
        if (!_state.Closing)
        {
            _graphics.Tick(_state, _replacing, _pointer ?? new PagePoint(_state.Width / 2, _state.Height / 2));
        }

        ProbeTick();
        ServiceLookup.Get<PageModuleCalls>().Pump(_state, live: !_state.Closing && !_replacing);

        // The crash of Chromium's graphics process a diagnostics script asked for: Chromium crashes its graphics on its own
        // debug page.
        if (!_state.Closing && _state.Browser is { } browser && ServiceLookup.Get<GraphicsCrashRequests>().Take())
        {
            ServiceLookup.Get<IBrowserView>().LoadUrl(browser, GpuCrashPage.AbsoluteUri);
        }
    }

    /// <inheritdoc />
    public void BeginFrame()
    {
        if (!_state.Closing && _state.Browser is { } browser)
        {
            ServiceLookup.Get<IBrowserView>().BeginFrame(browser);
        }
    }

    /// <inheritdoc />
    public void Navigate(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        _state.Request(url);
        if (_state.Browser is { } browser)
        {
            ServiceLookup.Get<IBrowserView>().LoadUrl(browser, url.AbsoluteUri);
        }
    }

    /// <inheritdoc />
    public void Resize(int width, int height)
    {
        _state.Width = width;
        _state.Height = height;
        if (_state.Browser is { } browser)
        {
            ServiceLookup.Get<IBrowserView>().WasResized(browser);
        }
    }

    /// <inheritdoc />
    public void RequestClose()
    {
        _state.Closing = true;
        _replacing = false;
        if (_state.Browser is { } browser)
        {
            ServiceLookup.Get<IBrowserView>().Close(browser);
        }
    }

    /// <inheritdoc />
    public void Shutdown()
    {
        if (!_initialized)
        {
            return;
        }

        if (!IsClosed)
        {
            throw new InvalidOperationException("The browser must close before CEF shuts down.");
        }

        DrainReadbacks();

        // The Diagnostics module's observer closes with the browser it observed; a call still waiting fails.
        ServiceLookup.Get<PageModuleCalls>().Close();

        // Chromium's graphics process ends with CEF: that end is Denice closing, not a part going down.
        ServiceLookup.Get<GraphicsAnnouncements>().Close();
        ServiceLookup.Get<IChromiumRuntime>().Shutdown();
        _audio.Finish();
        _initialized = false;
    }

    /// <inheritdoc />
    public void MouseMove(int x, int y, bool leave)
    {
        _pointer = leave ? null : new PagePoint(x, y);
        if (_state.Browser is { } browser)
        {
            ServiceLookup.Get<IBrowserView>().MouseMove(browser, x, y, leave);
        }
    }

    /// <inheritdoc />
    public void MouseClick(int x, int y, int button, bool mouseUp, int clickCount)
    {
        if (_state.Browser is { } browser)
        {
            ServiceLookup.Get<IBrowserView>().MouseClick(browser, x, y, button, mouseUp, clickCount);
        }
    }

    /// <inheritdoc />
    public void MouseWheel(int x, int y, int deltaX, int deltaY)
    {
        if (_state.Browser is { } browser)
        {
            ServiceLookup.Get<IBrowserView>().MouseWheel(browser, x, y, deltaX, deltaY);
        }
    }

    /// <summary>
    /// Replaces the browser once Chromium's graphics process is lost (<see cref="GraphicsLosses"/>): the old one closes, and
    /// once it has closed a new one opens the page last asked for. The page's offscreen view asks its graphics process for
    /// each frame and asks for no other until that frame is answered; a frame asked for as the process died is never
    /// answered (Chromium drops the answer with the dead connection), so the old view never draws again. A new browser has
    /// a new view. Nothing is replaced while DENICE closes the browser, and a loss during a replacement is the same one.
    /// </summary>
    private void ReplaceAfterGraphicsLoss()
    {
        bool lost = ServiceLookup.Get<GraphicsLosses>().Take();
        if (_state.Closing)
        {
            _replacing = false;
            return;
        }

        if (lost && !_replacing && _state.Browser is { } browser)
        {
            _replacing = true;
            _state.HidePopup(ServiceLookup.Get<IPlatformBrowserFrameSink>());
            ServiceLookup.Get<IBrowserView>().Close(browser);
        }

        // CEF may finish the close at once, inside Close, or in a later pump.
        if (_replacing && _state.Browser is null && _state.Requested is { } page)
        {
            _replacing = false;
            _state.Request(page);
            ServiceLookup.Get<IChromiumRuntime>().CreateBrowser(page, _state);
        }
    }

    /// <summary>Runs pending CEF work on this thread, then hands the mixed browser audio on.</summary>
    private void PumpCef()
    {
        ServiceLookup.Get<IChromiumRuntime>().DoMessageLoopWork();
        _audio.Pump();
    }

    /// <summary>
    /// Pumps the closed browser's CEF work until no paint has arrived for <see cref="DrainQuietSlices"/> slices in a row,
    /// at most <see cref="DrainLimitSlices"/>: every readback Chromium still had in flight finishes before CEF shuts down.
    /// CEF's shutdown tears down the GPU thread's Skia context, which runs a readback still in flight there and drops its
    /// video frame onto the GPU scheduler CEF has already freed (#189).
    /// </summary>
    private void DrainReadbacks()
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        int paints = _state.Paints;
        int quiet = 0;
        for (int slice = 0; slice < DrainLimitSlices && quiet < DrainQuietSlices; slice++)
        {
            PumpCef();
            Task.Delay(DrainSlice, clock).GetAwaiter().GetResult();
            quiet = _state.Paints == paints ? quiet + 1 : 0;
            paints = _state.Paints;
        }
    }

    private void ProbeTick()
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        int announced = ServiceLookup.Get<GraphicsProcessReporter>().Announcements;
        if (announced != _probeAnnounced)
        {
            _probeAnnounced = announced;
            _probeUpAt = clock.GetTimestamp();
            _probePaintsAtUp = _state.Paints;
            _probeAwaitingPicture = announced > 1;
            _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"graphics process #{announced} announced, paints={_state.Paints}"));
        }

        if (_probeAwaitingPicture && _state.Paints > _probePaintsAtUp)
        {
            _probeAwaitingPicture = false;
            _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"first picture after graphics process #{announced}: {clock.GetElapsedTime(_probeUpAt).TotalMilliseconds:F0} ms after it announced"));
        }

        if (!_state.Ready)
        {
            _probeInjected = false;
        }
        else if (!_probeInjected && _state.Browser is { } page)
        {
            _probeInjected = true;
            ServiceLookup.Get<IBrowserView>().RunScript(page, ProbeScript);
            _state.ProbeLine("page probe script run");
        }
        else if (announced > 1 && _probeMouse < announced && !_probeAwaitingPicture && _state.Browser is { } moved)
        {
            _probeMouse = announced;
            ServiceLookup.Get<IBrowserView>().MouseMove(moved, _state.Width / 2, _state.Height / 2, false);
            _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"mouse moved to {_state.Width / 2} {_state.Height / 2}"));
        }
    }
}
