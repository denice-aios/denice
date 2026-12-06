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

    /// <summary>
    /// The slices the crash at quit asks the page for frames before the close, about half a second: the page runs its GPU
    /// load (<see cref="GpuLoadScript"/>) and the frame that shows it is drawn and copied.
    /// </summary>
    internal const int GpuLoadSlices = 30;

    /// <summary>The page Chromium crashes its GPU thread for (content's debug URLs, <c>blink::kChromeUIGpuCrashURL</c>).</summary>
    internal static readonly Uri GpuCrashPage = new("chrome://gpucrash/");

    /// <summary>One slice: one pump, then a frame's wait.</summary>
    private static readonly TimeSpan Slice = TimeSpan.FromMilliseconds(1000.0 / 60);

    private readonly BrowserState _state = new();
    private readonly RedirectedBrowserAudio _audio = new();
    private bool _initialized;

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
    public void Start(Uri url, int width, int height, string cachePath, int debugPort)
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
        runtime.Initialize(cachePath, debugPort);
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

        // The mid-run graphics crash a diagnostics script asked for: Chromium crashes its own GPU thread, which runs in
        // this process, so the process ends.
        if (!_state.Closing && _state.Browser is { } browser && ServiceLookup.Get<GraphicsCrashRequests>().TakeNow())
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
        if (!_state.Closing && _state.Browser is { } loaded && ServiceLookup.Get<GraphicsCrashRequests>().TakeAtQuit())
        {
            LoadGpuBeforeClose(loaded);
        }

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

    /// <summary>Runs pending CEF work on this thread, then hands the mixed browser audio on.</summary>
    private void PumpCef()
    {
        ServiceLookup.Get<IChromiumRuntime>().DoMessageLoopWork();
        _audio.Pump();
    }

    /// <summary>
    /// The crash at quit a diagnostics script asked for: the page queues seconds of GPU work, then is asked for frames for
    /// <see cref="GpuLoadSlices"/> slices, so the frame that shows it is drawn and its copy back from the GPU waits behind
    /// that work through the close, the drain and CEF's shutdown (#189).
    /// </summary>
    private void LoadGpuBeforeClose(BrowserHandle browser)
    {
        ServiceLookup.Get<IBrowserView>().RunScript(browser, GpuLoadScript.Code);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        for (int slice = 0; slice < GpuLoadSlices; slice++)
        {
            ServiceLookup.Get<IBrowserView>().BeginFrame(browser);
            PumpSlice(clock);
        }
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
            PumpSlice(clock);
            quiet = _state.Paints == paints ? quiet + 1 : 0;
            paints = _state.Paints;
        }
    }

    /// <summary>One slice: the browser's CEF work, then a frame's wait.</summary>
    private void PumpSlice(TimeProvider clock)
    {
        PumpCef();
        Task.Delay(Slice, clock).GetAwaiter().GetResult();
    }
}
