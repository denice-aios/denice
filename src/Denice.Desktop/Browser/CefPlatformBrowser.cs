// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Browser;

/// <summary>
/// Runs stock CEF offscreen in the application's main thread, the same on every OS: the browser's lifecycle over the CEF
/// runtime (<see cref="IChromiumRuntime"/>, whose handler shells report into the <see cref="BrowserState"/>), with the OS's
/// part supplied by its <see cref="IChromiumHost"/>, its audio redirection and its page speech.
/// </summary>
internal sealed class CefPlatformBrowser : IPlatformBrowser
{
    private readonly BrowserState _state = new();
    private readonly IChromiumRuntime _runtime;
    private readonly RedirectedBrowserAudio? _audio;
    private bool _initialized;

    private CefPlatformBrowser(IChromiumRuntime runtime, RedirectedBrowserAudio? audio)
    {
        _runtime = runtime;
        _audio = audio;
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
    public void Start(Uri url, int width, int height, IPlatformBrowserFrameSink frames, IPlatformBrowserAudioSink audio, string cachePath, int debugPort)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (_initialized)
        {
            throw new InvalidOperationException("The browser has already started.");
        }

        _state.Width = width;
        _state.Height = height;
        _state.Request(url);
        _runtime.Load();

        // After CefRuntime.Load and before Initialize: the redirection must be in place before CEF creates any audio stream.
        _audio?.Install(audio);
        _runtime.Initialize(cachePath, debugPort);
        _initialized = true;
        try
        {
            _runtime.CreateBrowser(url, _state, frames, audio);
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

        _runtime.DoMessageLoopWork();
        _audio?.Pump();
        if (_state.TakeFailure() is { } message)
        {
            throw new InvalidOperationException(message);
        }
    }

    /// <inheritdoc />
    public void BeginFrame()
    {
        if (!_state.Closing)
        {
            _state.Browser?.BeginFrame();
        }
    }

    /// <inheritdoc />
    public void Navigate(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        _state.Request(url);
        _state.Browser?.LoadUrl(url.AbsoluteUri);
    }

    /// <inheritdoc />
    public void Resize(int width, int height)
    {
        _state.Width = width;
        _state.Height = height;
        _state.Browser?.WasResized();
    }

    /// <inheritdoc />
    public void RequestClose()
    {
        _state.Closing = true;
        _state.Browser?.Close();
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

        _runtime.Shutdown();
        _audio?.Finish();
        _initialized = false;
    }

    /// <inheritdoc />
    public void MouseMove(int x, int y, bool leave) => _state.Browser?.MouseMove(x, y, leave);

    /// <inheritdoc />
    public void MouseClick(int x, int y, int button, bool mouseUp, int clickCount) => _state.Browser?.MouseClick(x, y, button, mouseUp, clickCount);

    /// <inheritdoc />
    public void MouseWheel(int x, int y, int deltaX, int deltaY) => _state.Browser?.MouseWheel(x, y, deltaX, deltaY);

    /// <summary>Creates the browser over the OS's CEF host.</summary>
    /// <param name="chromium">The OS's CEF runtime, settings, switches and frame transport.</param>
    /// <param name="speech">The run's page speech, whose extension the browser loads while it is started.</param>
    /// <param name="audio">
    /// The browser's redirected audio, or null to keep Chromium's own output (fixtures that measure no audio, and the
    /// unredirected reference of the audio proof).
    /// </param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser Create(IChromiumHost chromium, IPageSpeech speech, RedirectedBrowserAudio? audio) =>
        Create(CefChromiumRuntime.Create(chromium, speech), audio);

    /// <summary>Creates the browser over a CEF runtime.</summary>
    /// <param name="runtime">The CEF runtime and its handler shells.</param>
    /// <param name="audio">The browser's redirected audio, or null to keep Chromium's own output.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser Create(IChromiumRuntime runtime, RedirectedBrowserAudio? audio)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return new CefPlatformBrowser(runtime, audio);
    }
}
