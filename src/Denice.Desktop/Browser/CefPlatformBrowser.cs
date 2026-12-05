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

        ServiceLookup.Get<IChromiumRuntime>().DoMessageLoopWork();
        _audio.Pump();
        if (_state.TakeFailure() is { } message)
        {
            throw new InvalidOperationException(message);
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
}
