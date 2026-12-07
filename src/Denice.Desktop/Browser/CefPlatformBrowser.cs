// Copyright (c) Denice.ai. All rights reserved.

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

    /// <summary>The page Chromium crashes its graphics process for (content's debug URLs, <c>blink::kChromeUIGpuCrashURL</c>).</summary>
    internal static readonly Uri GpuCrashPage = new("chrome://gpucrash/");

    /// <summary>One drain slice: one pump, then a frame's wait.</summary>
    private static readonly TimeSpan DrainSlice = TimeSpan.FromMilliseconds(1000.0 / 60);

    private readonly BrowserState _state = new();
    private readonly RedirectedBrowserAudio _audio = new();
    private bool _initialized;
    private bool _replacing;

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

        ReplaceAfterGraphicsLoss();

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
        else if (_replacing && _state.Browser is null && _state.Requested is { } page)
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
}
