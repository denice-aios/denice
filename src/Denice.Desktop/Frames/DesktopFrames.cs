// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// One run's frames on every OS: the orb scene on the window's GPU, the browser page and popup the window imported and
/// where they are shown, at most one rendered frame per 60 Hz slot of the run's <see cref="FrameClock"/>, each submitted to
/// the shared <see cref="RecordingPipeline"/>, and the frame statistics. The window only imports and draws; this decides
/// what, where and when. Chromium's paint callback and the frame loop share the layers under one lock.
/// </summary>
internal sealed class DesktopFrames : IDisposable
{
    private readonly Lock _layers = new();
    private readonly IDesktopWindow _window;
    private readonly RecordingPipeline _recording;
    private readonly FrameStatistics _statistics;
    private readonly TimeProvider _clock;
    private readonly OrbScene _scene;
    private FrameClock? _frames;
    private SKRect? _pageSource;
    private SKRect? _popupFrame;
    private SKRect _popupDestination;
    private bool _popupShown;
    private readonly Dictionary<int, SKRect> _tabSources = [];
    private List<Spike.EmbeddedView> _embedded = [];

    private DesktopFrames(IDesktopWindow window, RecordingPipeline recording, FrameStatistics statistics, TimeProvider clock)
    {
        _window = window;
        _recording = recording;
        _statistics = statistics;
        _clock = clock;
        _scene = OrbScene.Create(window.CreateSurface);
    }

    /// <summary>Gets a value indicating whether a page frame has been imported.</summary>
    internal bool HasPage
    {
        get
        {
            lock (_layers)
            {
                return _pageSource.HasValue;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => _scene.Dispose();

    /// <summary>Creates the run's frames over its window, drawing the orb's particle sprite on the window's GPU.</summary>
    /// <param name="window">The run's window, which outlives these frames.</param>
    /// <param name="recording">The run's recording pipeline.</param>
    /// <param name="statistics">The counters this run adds to.</param>
    /// <param name="clock">The run's clock.</param>
    /// <returns>The frames.</returns>
    internal static DesktopFrames Create(IDesktopWindow window, RecordingPipeline recording, FrameStatistics statistics, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(clock);
        return new DesktopFrames(window, recording, statistics, clock);
    }

    /// <summary>
    /// Gets the visible rectangle of a Chromium frame: its visible size, or the whole frame when Chromium gives none, which
    /// must lie inside the frame.
    /// </summary>
    /// <param name="width">The frame's pixel width.</param>
    /// <param name="height">The frame's pixel height.</param>
    /// <param name="visibleX">The visible horizontal offset.</param>
    /// <param name="visibleY">The visible vertical offset.</param>
    /// <param name="visibleWidth">The visible width, or zero for the whole frame.</param>
    /// <param name="visibleHeight">The visible height, or zero for the whole frame.</param>
    /// <param name="visible">The visible rectangle.</param>
    /// <returns><see langword="false"/> when the rectangle is empty or reaches outside the frame.</returns>
    internal static bool TryVisible(int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, out SKRect visible)
    {
        int cropWidth = visibleWidth > 0 ? visibleWidth : width;
        int cropHeight = visibleHeight > 0 ? visibleHeight : height;
        visible = SKRect.Create(visibleX, visibleY, cropWidth, cropHeight);
        return visibleX >= 0 && visibleY >= 0 && cropWidth > 0 && cropHeight > 0
            && (long)visibleX + cropWidth <= width && (long)visibleY + cropHeight <= height;
    }

    /// <summary>Starts the run's frame clock, with the recording's encoder when one is given; the first frame is rendered.</summary>
    /// <param name="encoders">Creates the recording's encoder, or <see langword="null"/> for no recording.</param>
    /// <exception cref="RecordingException">The encoder could not start or failed before its first frame.</exception>
    internal void Start(Func<IVideoEncoder>? encoders)
    {
        _frames = _recording.Start(_clock, encoders, _window.ShowStatus);
        Render();
    }

    /// <summary>Copies a borrowed browser frame into its layer through the window, and keeps its visible rectangle.</summary>
    /// <param name="layer">The frame's layer.</param>
    /// <param name="buffer">The callback-borrowed GPU buffer.</param>
    /// <param name="format">The Chromium color type.</param>
    /// <param name="width">The frame's pixel width.</param>
    /// <param name="height">The frame's pixel height.</param>
    /// <param name="visible">The frame's visible rectangle, from <see cref="TryVisible"/>.</param>
    /// <exception cref="BrowserFrameException">The window cannot import the frame.</exception>
    internal void Import(BrowserLayer layer, scoped in BrowserGpuBuffer buffer, int format, int width, int height, SKRect visible)
    {
        lock (_layers)
        {
            _window.ImportBrowserFrame(layer, in buffer, format, width, height);
            if (layer == BrowserLayer.Popup)
            {
                _popupFrame = visible;
            }
            else
            {
                _pageSource = visible;
            }

            _statistics.Imports++;
        }
    }

    /// <summary>SPIKE: copies a tab's frame into its own layer.</summary>
    internal void ImportTab(int tab, scoped in BrowserGpuBuffer buffer, int format, int width, int height, SKRect visible)
    {
        lock (_layers)
        {
            _window.ImportTabFrame(tab, in buffer, format, width, height);
            _tabSources[tab] = visible;
            _statistics.Imports++;
        }
    }

    /// <summary>SPIKE: which tabs are shown, and where in the scene.</summary>
    internal void SetEmbedded(List<Spike.EmbeddedView> views)
    {
        lock (_layers)
        {
            _embedded = views;
        }
    }

    /// <summary>Shows or hides the popup at its rectangle in scene coordinates.</summary>
    /// <param name="visible">Whether the popup is shown.</param>
    /// <param name="x">The horizontal position.</param>
    /// <param name="y">The vertical position.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    internal void Popup(bool visible, int x, int y, int width, int height)
    {
        lock (_layers)
        {
            _popupShown = visible;
            _popupDestination = SKRect.Create(x, y, width, height);
        }
    }

    /// <summary>
    /// Renders the frame of the current 60 Hz slot, unless that slot was rendered or the window has no visible area, and
    /// submits it to the recording at its slot.
    /// </summary>
    internal void Render()
    {
        FrameClock frames = _frames ?? throw new InvalidOperationException("The frame clock has not started.");
        SKSizeI size = _window.PixelSize;
        if (size.Width <= 0 || size.Height <= 0 || !frames.TryNextFrame(out long frameIndex, out double seconds))
        {
            return;
        }

        lock (_layers)
        {
            long renderStart = _clock.GetTimestamp();
            Present(seconds, size);
            _statistics.RenderMilliseconds += _clock.GetElapsedTime(renderStart).TotalMilliseconds;
            _recording.RecordFrame(frameIndex);
            _statistics.Frames++;
        }
    }

    /// <summary>Draws and presents the current layers at the window's current size, outside the frame clock.</summary>
    /// <param name="seconds">The orb's animation time.</param>
    internal void Present(double seconds)
    {
        lock (_layers)
        {
            Present(seconds, _window.PixelSize);
        }
    }

    private void Present(double seconds, SKSizeI size)
    {
        var draws = new List<Spike.EmbeddedDraw>(_embedded.Count);
        foreach (Spike.EmbeddedView view in _embedded)
        {
            if (_tabSources.TryGetValue(view.Tab, out SKRect source))
            {
                draws.Add(new Spike.EmbeddedDraw(view.Tab, source, view.Destination));
            }
        }

        var layout = new SceneLayout(
            _scene,
            OrbScene.AspectFit(OrbScene.Width, OrbScene.Height, size.Width, size.Height),
            _pageSource,
            _popupShown ? _popupFrame : null,
            _popupDestination,
            draws);
        _window.Present(seconds, in layout);
    }
}
