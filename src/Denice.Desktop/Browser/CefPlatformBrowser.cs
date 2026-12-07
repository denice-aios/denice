// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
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
          box.style.cssText = 'position:fixed;left:8px;top:8px;z-index:2147483647;padding:6px 10px;font:600 22px monospace;color:#fff;background:#c0392b;border-radius:6px';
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

    private static readonly TimeSpan ProbeCrashDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ProbeResumeDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ProbeReplaceAfter = TimeSpan.FromSeconds(5);

    private readonly BrowserState _state = new();
    private readonly RedirectedBrowserAudio _audio = new();
    private bool _initialized;
    private int _probeCrashes;
    private long _probeCrashAt = -1;
    private bool _probeHolding;
    private int _probeAnnounced;
    private long _probeUpAt = -1;
    private int _probePaintsAtUp;
    private bool _probeAwaitingPicture;
    private bool _probeReplacing;
    private bool _probeReplaced;
    private bool _probeMouseSent;
    private bool _probeInjected;

    /// <summary>
    /// Initializes a new instance of the <see cref="CefPlatformBrowser"/> class: the process's one browser, made only in
    /// the assembly's Register method.
    /// </summary>
    internal CefPlatformBrowser()
    {
    }

    /// <inheritdoc />
    public bool IsClosed => _state.Browser is null;

    /// <inheritdoc />
    public bool IsReady => _state.Ready;

    /// <inheritdoc />
    public string? LastLoadError => _state.LoadError;

    /// <inheritdoc />
    public SKRect? OrbSlot => _state.OrbSlot;

    /// <inheritdoc />
    public bool? ReducedMotion => _state.ReducedMotion;

    /// <inheritdoc />
    public void Start(Uri url, int width, int height, string cachePath, int debugPort, bool gpuOwnProcess)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (_initialized)
        {
            throw new InvalidOperationException("The browser has already started.");
        }

        IChromiumRuntime runtime = ServiceLookup.Get<IChromiumRuntime>();
        _state.Width = width;
        _state.Height = height;
        _state.ProbeZero = Now();
        _state.Request(url);
        runtime.Load();

        // After CefRuntime.Load and before Initialize: the redirection must be in place before CEF creates any audio stream.
        _audio.Install();
        runtime.Initialize(cachePath, debugPort, gpuOwnProcess ? ServiceLookup.Get<GraphicsAnnouncements>().Open() : null);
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

        ProbeTick();

        // The crash of Chromium's graphics process a diagnostics script asked for: Chromium crashes its graphics on its own
        // debug page.
        if (!_state.Closing && _state.Browser is { } browser && ServiceLookup.Get<GraphicsCrashRequests>().Take())
        {
            _probeCrashes++;
            if (_probeCrashes == 1)
            {
                // Probe: the first crash is forced with no begin frame outstanding: begin frames stop, and the crash comes
                // later, once the last one's ack has long returned.
                _probeHolding = true;
                _probeCrashAt = Now() + ToTicks(ProbeCrashDelay);
                _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"crash {_probeCrashes} mode=quiet: begin frames held, paints={_state.Paints}"));
            }
            else
            {
                _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"crash {_probeCrashes} mode=normal: begin frames flowing, paints={_state.Paints}"));
                ServiceLookup.Get<IBrowserView>().LoadUrl(browser, GpuCrashPage.AbsoluteUri);
            }
        }
    }

    /// <inheritdoc />
    public void BeginFrame()
    {
        if (!_probeHolding && !_state.Closing && _state.Browser is { } browser)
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

        // Chromium's graphics process ends with CEF: that end is Denice closing, not a part going down.
        ServiceLookup.Get<GraphicsAnnouncements>().Close();
        ServiceLookup.Get<IChromiumRuntime>().Shutdown();
        _audio.Finish();
        _initialized = false;
    }

    /// <inheritdoc />
    public void MouseMove(int x, int y, bool leave)
    {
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

    private static long Now() => ServiceLookup.Get<TimeProvider>().GetTimestamp();

    private static long ToTicks(TimeSpan span) => (long)(span.TotalSeconds * ServiceLookup.Get<TimeProvider>().TimestampFrequency);

    private static TimeSpan Since(long then) => ServiceLookup.Get<TimeProvider>().GetElapsedTime(then);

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
        if (_state.Closing)
        {
            return;
        }

        if (_probeCrashAt >= 0 && Now() >= _probeCrashAt && _state.Browser is { } quiet)
        {
            _probeCrashAt = -1;
            _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"crash 1 forced now, no begin frame asked for {ProbeCrashDelay.TotalMilliseconds} ms, paints={_state.Paints}"));
            ServiceLookup.Get<IBrowserView>().LoadUrl(quiet, GpuCrashPage.AbsoluteUri);
        }

        ProbeGraphics();
        ProbeReplace();
        ProbePage();
    }

    private void ProbeGraphics()
    {
        int announced = ServiceLookup.Get<GraphicsProcessReporter>().Announcements;
        if (announced != _probeAnnounced)
        {
            _probeAnnounced = announced;
            if (announced > 1)
            {
                _probeUpAt = Now();
                _probePaintsAtUp = _state.Paints;
                _probeAwaitingPicture = true;
                _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"graphics process #{announced} announced, paints={_state.Paints}"));
            }
        }

        if (_probeHolding && _probeUpAt >= 0 && Since(_probeUpAt) >= ProbeResumeDelay)
        {
            _probeHolding = false;
            _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"begin frames resumed, paints={_state.Paints}"));
        }

        if (_probeAwaitingPicture && _state.Paints > _probePaintsAtUp)
        {
            _probeAwaitingPicture = false;
            _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"first picture after graphics process #{announced}: {Since(_probeUpAt).TotalMilliseconds:F0} ms after it announced, replaced={_probeReplaced}"));
        }
    }

    private void ProbeReplace()
    {
        int announced = _probeAnnounced;
        if (_probeAwaitingPicture && !_probeHolding && !_probeReplacing && !_probeReplaced && _probeCrashes >= 2 && Since(_probeUpAt) >= ProbeReplaceAfter && _state.Browser is { } stuck)
        {
            _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"no picture {ProbeReplaceAfter.TotalSeconds} s after graphics process #{announced}: replacing the browser"));
            _probeReplacing = true;
            ServiceLookup.Get<IBrowserView>().Close(stuck);
        }

        if (_probeReplacing && _state.Browser is null && _state.Requested is { } url)
        {
            _probeReplacing = false;
            _probeReplaced = true;
            _state.Request(url);
            ServiceLookup.Get<IChromiumRuntime>().CreateBrowser(url, _state);
            _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"browser replaced, paints={_state.Paints}"));
        }
    }

    private void ProbePage()
    {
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

        if (_probeReplaced && !_probeAwaitingPicture && !_probeMouseSent && _state.Browser is { } replaced)
        {
            _probeMouseSent = true;
            ServiceLookup.Get<IBrowserView>().MouseMove(replaced, _state.Width / 2, _state.Height / 2, false);
            _state.ProbeLine(string.Create(CultureInfo.InvariantCulture, $"mouse moved to {_state.Width / 2} {_state.Height / 2}"));
        }
    }
}
