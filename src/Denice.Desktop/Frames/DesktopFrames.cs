// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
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
/// (<see cref="ShowPendingStatus"/>), so the frames thread never asks the window's OS objects anything.
/// </summary>
internal sealed class DesktopFrames : IDisposable
{
    private readonly Lock _layers = new();
    private readonly RecordingPipeline _recording;
    private readonly FrameStatistics _statistics;
    private readonly OrbScene _scene;
    private readonly BootShow _show;
    private readonly LayoutNumbers _layout;
    private FrameClock? _frames;
    private SKRect? _pageSource;
    private SKRect? _popupFrame;
    private SKRect _popupDestination;
    private bool _popupShown;
    private SKRect? _orbSlot;
    private SKSizeI _pixels;
    private SKSizeI _points;
    private long? _silenceMark;
    private string? _pendingStatus;
    private bool _presented;
    private TimeSpan? _lastRendered;
    private TimeSpan _pausedAtLastRender;

    private DesktopFrames(IDesktopWindow window, RecordingPipeline recording, FrameStatistics statistics, BootShow show, LayoutNumbers layout)
    {
        _recording = recording;
        _statistics = statistics;
        _show = show;
        _layout = layout;
        _pixels = window.PixelSize;
        _points = window.PointSize;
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
    /// <returns>The frames.</returns>
    internal static DesktopFrames Create(IDesktopWindow window, RecordingPipeline recording, FrameStatistics statistics, BootShow show)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(show);
        return new DesktopFrames(window, recording, statistics, show, LayoutNumbers.Screen);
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
    /// Denice is ready: the boot show's jitter follows once the mark has had its minimum hold. The first call counts; the
    /// statistics keep when it reached the show and when the jitter starts, on the frame clock the recording follows.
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

    /// <summary>Takes the window's size, read on the main thread, for the frames that follow.</summary>
    /// <param name="pixels">The window's drawable size in pixels.</param>
    /// <param name="points">The window's content size in points.</param>
    internal void FollowWindow(SKSizeI pixels, SKSizeI points)
    {
        lock (_layers)
        {
            _pixels = pixels;
            _points = points;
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
        long entered = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        lock (_layers)
        {
            long acquired = Step("main thread: waiting for the layers to import a browser frame", entered);
            using (ServiceLookup.Get<IDesktopWindow>().UseGpu())
            {
                ServiceLookup.Get<IDesktopWindow>().ImportBrowserFrame(layer, in buffer, format, width, height);
            }

            long imported = Step("main thread: importing a browser frame, holding the layers [" + ServiceLookup.Get<IDesktopWindow>().LastCopyTiming + "]", acquired);
            if (_frames is { } clockOrigin)
            {
                TimeProvider time = ServiceLookup.Get<TimeProvider>();
                _statistics.Event(time.GetElapsedTime(clockOrigin.OriginTimestamp, entered), string.Create(CultureInfo.InvariantCulture, $"browser {layer} frame {width}x{height} arrived; imported after {time.GetElapsedTime(entered, imported).TotalMilliseconds:F0} ms"));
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
        long entered = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        lock (_layers)
        {
            _ = Step("frames thread: waiting for the layers", entered);
            SKSizeI size = _pixels;
            if (size.Width <= 0 || size.Height <= 0 || !frames.TryNextFrame(out long frameIndex, out double seconds))
            {
                return false;
            }

            KeepGap(TimeSpan.FromSeconds(seconds));
            long accepted = _recording.AcceptedFrames;
            long dropped = _recording.DroppedFrames;
            using (ServiceLookup.Get<IDesktopWindow>().UseGpu())
            {
                TimeProvider clock = ServiceLookup.Get<TimeProvider>();
                long renderStart = clock.GetTimestamp();
                Present(seconds, size);
                _statistics.RenderMilliseconds += clock.GetElapsedTime(renderStart).TotalMilliseconds;
                long recordStart = Step("frames thread: drawing and presenting", renderStart);
                if (ServiceLookup.Get<IDesktopWindow>().TryTakeGpuProbe(out TimeSpan ago, out TimeSpan took) && took.TotalMilliseconds >= 20)
                {
                    _statistics.Event(TimeSpan.FromSeconds(seconds) - ago, string.Create(CultureInfo.InvariantCulture, $"GPU busy: a 4 KB blit on its own queue took {took.TotalMilliseconds:F0} ms"));
                }

                double capture = _recording.CaptureMilliseconds;
                double held = _recording.HeldMilliseconds;
                double audio = _recording.AudioMilliseconds;
                _recording.RecordFrame(frameIndex);
                string? encoder = _recording.IsRecording ? ServiceLookup.Get<IVideoEncoder>().TakeTiming() : null;
                _ = Step(string.Create(CultureInfo.InvariantCulture, $"frames thread: recording the frame (capture and submit {_recording.CaptureMilliseconds - capture:F0} ms, held frames {_recording.HeldMilliseconds - held:F0} ms, audio {_recording.AudioMilliseconds - audio:F0} ms; encoder: {encoder})"), recordStart);
            }

            _statistics.Frames++;
            _statistics.FrameRendered(TimeSpan.FromSeconds(seconds), _recording.AcceptedFrames - accepted, _recording.DroppedFrames - dropped);
        }

        return true;
    }

    /// <summary>Draws and presents the current layers at the window's last followed size, outside the frame clock.</summary>
    /// <param name="seconds">The orb's animation time.</param>
    internal void Present(double seconds)
    {
        lock (_layers)
        {
            using (ServiceLookup.Get<IDesktopWindow>().UseGpu())
            {
                Present(seconds, _pixels);
            }
        }
    }

    /// <summary>
    /// Keeps a step of the frames or main thread that started at a timestamp of the run's clock in the stall trace, when it
    /// took long (<see cref="FrameStatistics.Stall"/>), on the frame clock once it has started.
    /// </summary>
    /// <param name="step">What the step was, and on which thread.</param>
    /// <param name="started">The step's start, a timestamp of the run's clock.</param>
    /// <returns>The step's end, a timestamp of the run's clock.</returns>
    internal long Step(string step, long started)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long ended = clock.GetTimestamp();
        if (_frames is { } frames)
        {
            TimeSpan took = clock.GetElapsedTime(started, ended);
            _statistics.Stall(clock.GetElapsedTime(frames.OriginTimestamp, started), took, step);
        }

        return ended;
    }

    /// <summary>Keeps the gap since the previous rendered frame in the stall trace when it was long, with the GC's pauses in it.</summary>
    private void KeepGap(TimeSpan at)
    {
        TimeSpan paused = GC.GetTotalPauseDuration();
        if (_lastRendered is null)
        {
            _statistics.Event(at, string.Create(CultureInfo.InvariantCulture, $"first frame at wall clock {ServiceLookup.Get<TimeProvider>().GetUtcNow().ToUnixTimeMilliseconds()} ms"));
        }

        if (_lastRendered is { } last)
        {
            _statistics.Stall(last, at - last, string.Create(CultureInfo.InvariantCulture, $"frames thread: no frame rendered (GC paused {(paused - _pausedAtLastRender).TotalMilliseconds:F0} ms meanwhile)"));
        }

        _lastRendered = at;
        _pausedAtLastRender = paused;
    }

    private void KeepStatus(string status)
    {
        lock (_layers)
        {
            _pendingStatus = status;
        }
    }

    private void Present(double seconds, SKSizeI size)
    {
        // The scene is the window's content in points, covering the whole drawable.
        SKSizeI scene = _points;
        var layout = new SceneLayout(
            _scene,
            scene,
            SKRect.Create(size.Width, size.Height),
            _orbSlot ?? _layout.NoneOrbSlot(scene),
            _pageSource,
            _popupShown ? _popupFrame : null,
            _popupDestination,
            _show.Advance(seconds));
        ServiceLookup.Get<IDesktopWindow>().Present(seconds, in layout);
        _presented = true;
    }
}
