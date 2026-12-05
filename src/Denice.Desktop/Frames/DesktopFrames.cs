// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// One run's frames on every OS: the orb on the window's GPU, from the first frame, playing the boot show
/// (<see cref="BootShow"/>) in the slot the screen reported, or before any report in the None layout's slot from the
/// layout numbers, where the startup page will report it; the browser page and popup the window imported and where they
/// are shown; at most one rendered frame per 60 Hz slot of the run's <see cref="FrameClock"/>, each submitted to the shared
/// <see cref="RecordingPipeline"/>; and the frame statistics. The window only imports and draws; this decides what, where
/// and when. Frames are rendered on the frames thread (<see cref="FrameThread"/>) while the main thread imports Chromium's
/// frames and follows the window: both share the layers, the show and the window's GPU under one lock, and each GPU step
/// runs inside the window's GPU scope (<see cref="IDesktopWindow.UseGpu"/>). The window's size reaches the frames from the
/// main thread (<see cref="FollowWindow"/>), and a status the recording shows is held for the main thread
/// (<see cref="ShowPendingStatus"/>), so the frames thread never asks the window's OS objects anything. The scene and the
/// composition it is drawn into follow the window, or, for a recording at a fixed size, stay that size at one pixel per
/// point while the window shows the composition fitted.
/// </summary>
internal sealed class DesktopFrames : IDisposable
{
    private readonly Lock _layers = new();
    private readonly RecordingPipeline _recording;
    private readonly FrameStatistics _statistics;
    private readonly OrbScene _scene;
    private readonly BootShow _show;
    private readonly LayoutNumbers _layout;
    private readonly SKSizeI? _fixed;
    private FrameClock? _frames;
    private SKRect? _pageSource;
    private SKRect? _popupFrame;
    private SKRect _popupDestination;
    private bool _popupShown;
    private SKRect? _orbSlot;
    private SKSizeI _pixels;
    private SKSizeI _points;
    private SKSizeI _window;
    private long? _silenceMark;
    private string? _pendingStatus;
    private bool _presented;

    private DesktopFrames(IDesktopWindow window, RecordingPipeline recording, FrameStatistics statistics, BootShow show, LayoutNumbers layout, SKSizeI? composition)
    {
        _recording = recording;
        _statistics = statistics;
        _show = show;
        _layout = layout;
        _fixed = composition;
        _window = window.PixelSize;
        _pixels = composition ?? _window;
        _points = composition ?? window.PointSize;
        using (window.UseGpu())
        {
            _scene = OrbScene.Create(window.CreateSurface);
        }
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

    /// <summary>Gets a value indicating whether a frame has been presented; the run reports the first to the start's timeline.</summary>
    internal bool Presented
    {
        get
        {
            lock (_layers)
            {
                return _presented;
            }
        }
    }

    /// <summary>Gets a value indicating whether the boot show has reached idle's end.</summary>
    internal bool ShowFinished
    {
        get
        {
            lock (_layers)
            {
                return _show.Finished;
            }
        }
    }

    /// <summary>Gets the scene's size in points, the page's viewport: the window's content, or the fixed composition.</summary>
    internal SKSizeI Scene
    {
        get
        {
            lock (_layers)
            {
                return _points;
            }
        }
    }

    /// <summary>Gets the composition's size in pixels, which a recording records: the window's drawable, or the fixed size.</summary>
    internal SKSizeI Composition
    {
        get
        {
            lock (_layers)
            {
                return _pixels;
            }
        }
    }

    /// <summary>Gets how the scene sits in the window, for the window's pointer input.</summary>
    internal SceneFit Fit => new(_fixed ?? SKSizeI.Empty);

    /// <summary>
    /// Gets or sets the orb's slot in the scene, as the screen last reported it; before the first report the orb is drawn in
    /// the None layout's slot.
    /// </summary>
    internal SKRect? OrbSlot
    {
        get
        {
            lock (_layers)
            {
                return _orbSlot;
            }
        }

        set
        {
            lock (_layers)
            {
                _orbSlot = value;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => _scene.Dispose();

    /// <summary>Creates the run's frames over its window, drawing the orb's sprite on the window's GPU.</summary>
    /// <param name="window">The run's opened window, which outlives these frames; got from the lookup at each use.</param>
    /// <param name="recording">The run's recording pipeline.</param>
    /// <param name="statistics">The counters this run adds to.</param>
    /// <param name="show">The boot show the orb plays from the first frame.</param>
    /// <param name="composition">
    /// The fixed size the scene is drawn and recorded at, one pixel per point, or <see langword="null"/> to follow the window.
    /// </param>
    /// <returns>The frames.</returns>
    internal static DesktopFrames Create(IDesktopWindow window, RecordingPipeline recording, FrameStatistics statistics, BootShow show, SKSizeI? composition)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(show);
        return new DesktopFrames(window, recording, statistics, show, LayoutNumbers.Screen, composition);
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

    /// <summary>
    /// Starts the run's frame clock, with the recording's encoder when one is given; the first frame is rendered. The calling
    /// thread becomes the recording's thread and renders every frame after.
    /// </summary>
    /// <param name="encoders">Creates the recording's encoder, or <see langword="null"/> for no recording.</param>
    /// <exception cref="RecordingException">The encoder could not start or failed before its first frame.</exception>
    internal void Start(Func<IVideoEncoder>? encoders)
    {
        WithGpu(() => _frames = _recording.Start(encoders, KeepStatus));
        Render();
    }

    /// <summary>
    /// Denice is ready: the boot show's jitter follows once the mark has had its minimum hold, and its sound is handed to the
    /// mixer now, to start at its planned moment on the frame clock whether or not a frame is drawn then. The first call
    /// counts; the statistics keep when it reached the show and when the jitter starts, on the frame clock the recording
    /// follows.
    /// </summary>
    internal void Ready()
    {
        FrameClock frames = _frames ?? throw new InvalidOperationException("The frame clock has not started.");
        lock (_layers)
        {
            if (_show.IsReady)
            {
                return;
            }

            double seconds = frames.Elapsed.TotalSeconds;
            _show.Ready(seconds);
            ServiceLookup.Get<MixerCore>().PlaySound(_show.Sound!, frames.HostNanoseconds(_show.SoundAt));
            _statistics.ShowReady(seconds, _show.JitterAt);
        }
    }

    /// <summary>Follows the page's motion preference in the boot show; with no report yet, full motion.</summary>
    /// <param name="reduced">Whether the page's reader prefers reduced motion, or <see langword="null"/> before its first report.</param>
    internal void FollowMotion(bool? reduced)
    {
        lock (_layers)
        {
            _show.FollowMotion(reduced ?? false);
        }
    }

    /// <summary>
    /// Takes the window's size, read on the main thread, for the frames that follow: the drawable the composition is shown
    /// in, and, unless the composition is fixed, the scene and the composition too.
    /// </summary>
    /// <param name="pixels">The window's drawable size in pixels.</param>
    /// <param name="points">The window's content size in points.</param>
    internal void FollowWindow(SKSizeI pixels, SKSizeI points)
    {
        lock (_layers)
        {
            _window = pixels;
            _pixels = _fixed ?? pixels;
            _points = _fixed ?? points;
        }
    }

    /// <summary>Shows, on the main thread, the status the recording kept for the window's title since the last call.</summary>
    internal void ShowPendingStatus()
    {
        string? status;
        lock (_layers)
        {
            status = _pendingStatus;
            _pendingStatus = null;
        }

        if (status is not null)
        {
            ServiceLookup.Get<IDesktopWindow>().ShowStatus(status);
        }
    }

    /// <summary>Runs GPU work of the run, such as finishing the recording, under the frames' lock in the window's GPU scope.</summary>
    /// <param name="work">The work.</param>
    internal void WithGpu(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_layers)
        {
            using (ServiceLookup.Get<IDesktopWindow>().UseGpu())
            {
                work();
            }
        }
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
            using (ServiceLookup.Get<IDesktopWindow>().UseGpu())
            {
                ServiceLookup.Get<IDesktopWindow>().ImportBrowserFrame(layer, in buffer, format, width, height);
            }

            if (layer == BrowserLayer.Popup)
            {
                _popupFrame = visible;
            }
            else
            {
                _pageSource = visible;
            }

            _statistics.Imports++;
            if (_frames is { } frames)
            {
                _statistics.BrowserFrameImported(frames.Elapsed);
            }
        }
    }

    /// <summary>Counts a browser frame asked for (a begin-frame sent to Chromium) on the run's frame clock.</summary>
    internal void BrowserFrameAsked()
    {
        if (_frames is { } frames)
        {
            _statistics.BrowserFrameAsked(frames.Elapsed);
        }
    }

    /// <summary>Counts browser audio that reached the recording's thread, on the run's frame clock.</summary>
    /// <param name="sampleFrames">The sample frames that arrived.</param>
    internal void AudioArrived(int sampleFrames)
    {
        if (_frames is { } frames)
        {
            _statistics.AudioArrivedAt(frames.Elapsed, sampleFrames);
        }
    }

    /// <summary>Counts how far a mixer silence mark that reached the recording's thread moved the silence, on the run's frame clock.</summary>
    /// <param name="pts">The end of the silence, in milliseconds on the packets' timestamp base.</param>
    internal void SilenceMarked(long pts)
    {
        long moved = _silenceMark is { } previous ? pts - previous : 0;
        _silenceMark = pts;
        if (_frames is { } frames)
        {
            _statistics.SilenceMarkedAt(frames.Elapsed, moved);
        }
    }

    /// <summary>Shows or hides the popup at its rectangle in scene coordinates (the page's points).</summary>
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
    /// submits it to the recording at its slot. Called on the thread that started the frames.
    /// </summary>
    /// <returns><see langword="true"/> when this call rendered the slot's frame: one tick of the run's frame clock.</returns>
    internal bool Render()
    {
        FrameClock frames = _frames ?? throw new InvalidOperationException("The frame clock has not started.");
        lock (_layers)
        {
            if (_window.Width <= 0 || _window.Height <= 0 || !frames.TryNextFrame(out long frameIndex, out double seconds))
            {
                return false;
            }

            long accepted = _recording.AcceptedFrames;
            long dropped = _recording.DroppedFrames;
            using (ServiceLookup.Get<IDesktopWindow>().UseGpu())
            {
                TimeProvider clock = ServiceLookup.Get<TimeProvider>();
                long renderStart = clock.GetTimestamp();
                PresentLayers(seconds);
                _statistics.RenderMilliseconds += clock.GetElapsedTime(renderStart).TotalMilliseconds;
                _recording.RecordFrame(frameIndex);
            }

            _statistics.Frames++;
            _statistics.FrameRendered(TimeSpan.FromSeconds(seconds), _recording.AcceptedFrames - accepted, _recording.DroppedFrames - dropped);
        }

        return true;
    }

    /// <summary>Draws and presents the current layers at the last followed sizes, outside the frame clock.</summary>
    /// <param name="seconds">The orb's animation time.</param>
    internal void Present(double seconds)
    {
        lock (_layers)
        {
            using (ServiceLookup.Get<IDesktopWindow>().UseGpu())
            {
                PresentLayers(seconds);
            }
        }
    }

    private void KeepStatus(string status)
    {
        lock (_layers)
        {
            _pendingStatus = status;
        }
    }

    private void PresentLayers(double seconds)
    {
        // The scene covers the whole composition, which the window shows fitted into its drawable.
        SKSizeI scene = _points;
        var layout = new SceneLayout(
            _scene,
            scene,
            SKRect.Create(_pixels.Width, _pixels.Height),
            _window,
            _orbSlot ?? _layout.NoneOrbSlot(scene),
            _pageSource,
            _popupShown ? _popupFrame : null,
            _popupDestination,
            _show.Advance(seconds));
        ServiceLookup.Get<IDesktopWindow>().Present(seconds, in layout);
        _presented = true;
    }
}
