// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;
using Denice.Desktop.Recording;
using Denice.Desktop.Settings;
using Denice.Desktop.Startup;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.Desktop.Frames;

/// <summary>
/// One run's frames on every OS: the orb on the window's GPU, from the first frame, Degraded while any part reported to
/// the status door is Down (read each frame), playing the orb's display stack (<see cref="OrbStage"/>: the boot show,
/// <see cref="BootShow"/>, first, then the showings on the stack, <see cref="OrbStack"/>) in the slot the screen reported, or before any report in the None layout's slot from the
/// layout numbers, where the startup page will report it, as the main camera shows it (<see cref="MainCamera"/>: grown by
/// its zoom inside the orb area the screen reported with the slot); the browser page and popup the window imported and where they
/// are shown; at most one rendered frame per 60 Hz slot of the run's <see cref="FrameClock"/>, each submitted to the shared
/// <see cref="RecordingPipeline"/>; and the frame statistics. The window only imports and draws; this decides what, where
/// and when. Each thread owns its GPU context (frame-ownership design, approved by Tim on 2026-12-05): the main thread
/// imports Chromium's frames into the layers' pictures (<see cref="LayerPictures"/>) and the frames thread
/// (<see cref="FrameThread"/>) draws the latest finished ones, so neither waits for the other. The one lock guards only
/// small state (the window's size, the orb's slot, the popup, the boot show, a pending title, the counters) and each
/// layer's picture swap; nothing inside it calls the GPU, the window or the encoder, or waits. The window's size reaches
/// the frames from the main thread (<see cref="FollowWindow"/>), and a status the recording shows is held for the main
/// thread (<see cref="ShowPendingStatus"/>), so the frames thread never asks the window's OS objects anything. The scene and
/// the composition it is drawn into follow the window, or, for a recording at a fixed size, stay that size at one pixel per
/// point while the window shows the composition fitted.
/// </summary>
internal sealed class DesktopFrames
{
    // The slots of the frame clock the latest frame on screen may be behind the start's decision: the frame being drawn and the
    // frame being presented.
    private const int FinalAnimationSlots = 2;
    private const string FrameClockNotStarted = "The frame clock has not started.";

    private static readonly TimeSpan PictureWaitPoll = TimeSpan.FromMilliseconds(1);
    private readonly Lock _state = new();
    private readonly RecordingPipeline _recording;
    private readonly FrameStatistics _statistics;
    private readonly BootShow _show;
    private readonly OrbStage _stage;
    private readonly LayoutNumbers _layout;
    private readonly LayerPictures _page = new();
    private readonly LayerPictures _popup = new();
    private readonly SKSizeI? _fixed;
    private OrbScene? _scene;
    private FrameClock? _frames;
    private SKRect _popupDestination;
    private bool _popupShown;
    private SKRect? _orbSlot;
    private SKRect? _orbArea;
    private SKRect? _shownSlot;
    private SKRect? _shownArea;
    private SKSizeI _pixels;
    private SKSizeI _points;
    private SKSizeI _window;
    private long? _silenceMark;
    private string? _pendingStatus;
    private string? _startupFailure;
    private bool _presented;
    private bool _drawing;
    private long _previousSignaled = -1;
    private long _lastSignaled = -1;
    private bool _degraded;
    private double _drawnSeconds = double.NegativeInfinity;

    // The frames thread's, read lock-free by the start's commit on the audio thread: the host moment of the latest frame-clock
    // frame shown on screen, and the longest wait between two such frames since the finish was planned.
    private long _onScreenAt = long.MinValue;
    private long _finishLongestGap;

    // The plan whose coin turn a frame submitted to the screen showed finished, as its jitter's moment's bits; whether the
    // frame laid out last showed the turn finished.
    private long _turnShownFor = long.MinValue;
    private long _finishPlans;
    private long _finishPlan;
    private FinishPlan _issuedPlan;

    // The main thread's own: the last frame-clock slot a frame request was sent to Chromium in.
    private long _lastRequested = -1;

    // The frames thread's own: the last rendered frame's time, end and parts, and the posted work run since it.
    private (double Seconds, long Ended, FrameStatistics.FrameTiming Timing)? _lastFrame;
    private double _postedWork;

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

        // Last, so nothing in the constructor can fail once the stage owns the boot showing's figure.
        _stage = OrbStage.Create(show, ServiceLookup.Get<OrbStack>().TakeBoot());
    }

    /// <summary>Gets a value indicating whether a page frame has been imported.</summary>
    internal bool HasPage
    {
        get
        {
            lock (_state)
            {
                return _page.HasPicture;
            }
        }
    }

    /// <summary>Gets a value indicating whether a frame has been presented; the run reports the first to the start's timeline.</summary>
    internal bool Presented
    {
        get
        {
            lock (_state)
            {
                return _presented;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether the boot show is over: it has reached idle's end, or handed the orb straight to a
    /// showing waiting on the stack (<see cref="OrbStage"/>).
    /// </summary>
    internal bool ShowFinished
    {
        get
        {
            lock (_state)
            {
                return _stage.Walking;
            }
        }
    }

    /// <summary>Gets the time on the frame clock now, in seconds.</summary>
    internal double Seconds => (_frames ?? throw new InvalidOperationException(FrameClockNotStarted)).Elapsed.TotalSeconds;

    /// <summary>Gets a value indicating whether the boot show's jitter, its thump, has started in a frame drawn.</summary>
    internal bool Thumped
    {
        get
        {
            lock (_state)
            {
                return _drawnSeconds >= _show.JitterAt;
            }
        }
    }

    /// <summary>Gets the scene's size in points, the page's viewport: the window's content, or the fixed composition.</summary>
    internal SKSizeI Scene
    {
        get
        {
            lock (_state)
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
            lock (_state)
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
            lock (_state)
            {
                return _orbSlot;
            }
        }

        set
        {
            lock (_state)
            {
                _orbSlot = value;
            }
        }
    }

    /// <summary>
    /// Gets or sets the layout's orb area the slot sits in, as the screen last reported it; before the first report, the None
    /// layout's area. The main camera's zoom grows the orb inside it (<see cref="MainCamera"/>).
    /// </summary>
    internal SKRect? OrbArea
    {
        get
        {
            lock (_state)
            {
                return _orbArea;
            }
        }

        set
        {
            lock (_state)
            {
                _orbArea = value;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether the calling thread holds the frames' lock; a window used inside it breaks the rule
    /// that the lock never wraps GPU work, which the tests' window checks on every call.
    /// </summary>
    internal bool HoldsLock => _state.IsHeldByCurrentThread;

    /// <summary>
    /// Gets a value indicating whether the window has a visible area, so frames are drawn and asked for; read under the
    /// frames' lock.
    /// </summary>
    private bool HasVisibleArea => _window.Width > 0 && _window.Height > 0;

    /// <summary>Creates the run's frames over its opened window; nothing is drawn until <see cref="Start"/>.</summary>
    /// <param name="window">The run's opened window, which outlives these frames; got from the lookup at each use.</param>
    /// <param name="recording">The run's recording pipeline.</param>
    /// <param name="statistics">The counters this run adds to.</param>
    /// <param name="show">The boot show the orb plays from the first frame, its logo the stack's boot showing (<see cref="OrbStack.TakeBoot"/>).</param>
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
    /// Binds the window's draw context to the calling thread, which becomes the frames thread, and makes the orb's sprite on
    /// it, with its fog's work split across half the machine's logical processors (<see cref="OrbWorkers.CountFor"/>).
    /// <see cref="Start"/> begins drawing when it has not begun.
    /// </summary>
    internal void BeginDrawing()
    {
        if (_drawing)
        {
            return;
        }

        ServiceLookup.Get<IWindowFrames>().BeginDrawing();
        _drawing = true;
        _scene = OrbScene.Create(ServiceLookup.Get<IWindowFrames>().CreateSurface, OrbWorkers.CountFor(ServiceLookup.Get<IMachineFacts>().Processor.LogicalThreads));
    }

    /// <summary>
    /// Begins drawing on the calling thread, starts the run's frame clock, with the recording's encoder when one is given,
    /// and renders the first frame. The calling thread becomes the frames thread and the recording's thread, and renders
    /// every frame after. A recording writes its movie's origin on the lookup's clock as it starts,
    /// <c>recording origin timestamp=&lt;origin&gt; frequency=&lt;ticks per second&gt; ms=...</c>: an event's movie seconds are
    /// (its timestamp − origin) / frequency.
    /// </summary>
    /// <param name="encoders">Creates the recording's encoder, or <see langword="null"/> for no recording.</param>
    /// <exception cref="RecordingException">The encoder could not start or failed before its first frame.</exception>
    internal void Start(Func<IVideoEncoder>? encoders)
    {
        BeginDrawing();
        FrameClock frames = _recording.Start(encoders, KeepStatus);
        _frames = frames;
        if (_recording.IsRecording)
        {
            ServiceLookup.Get<IConsole>().WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"recording origin timestamp={frames.OriginTimestamp} frequency={ServiceLookup.Get<TimeProvider>().TimestampFrequency} ms={ServiceLookup.Get<IRunClock>().MillisecondsAt(frames.OriginTimestamp)}"));
        }

        Render();
    }

    /// <summary>
    /// Ends drawing on the frames thread: the stage's figures are released (<see cref="OrbStage.Dispose"/>), the orb's sprite
    /// is released and the window's draw context is released from the thread, so the main thread can close the window.
    /// Ending frames that never started releases only the stage's figures.
    /// </summary>
    internal void EndDrawing()
    {
        // The stage's figures are used only on this thread, by the frames: released after the last frame, drawn or not.
        _stage.Dispose();
        if (!_drawing)
        {
            return;
        }

        _scene?.Dispose();
        _scene = null;
        _drawing = false;
        ServiceLookup.Get<IWindowFrames>().EndDrawing();
    }

    /// <summary>
    /// Gets the time on the frame clock at a moment of the lookup's clock: the seconds from the frame clock's origin to
    /// <paramref name="timestamp"/>, negative for a moment before it, as <see cref="Seconds"/> reads now.
    /// </summary>
    /// <param name="timestamp">The lookup's clock's timestamp of the moment.</param>
    /// <returns>The seconds on the frame clock.</returns>
    internal double SecondsAt(long timestamp) =>
        ServiceLookup.Get<TimeProvider>().GetElapsedTime((_frames ?? throw new InvalidOperationException(FrameClockNotStarted)).OriginTimestamp, timestamp).TotalSeconds;

    /// <summary>
    /// Plans the start's finish, its last step: the boot show's jitter, the thump, lands at the first return to the mark that
    /// is a shared keyframe and leaves the warm-up its time after <paramref name="fromSeconds"/>, and the warm-up's lead, the
    /// static and hum, is due that lead before it. Nothing is played here: the page plays the lead, and the hit follows only
    /// if the start commits. The jitter starts only once <paramref name="release"/> answers that the start went online. The
    /// first call counts; the statistics keep when the plan reached the show and when the jitter is due, on the frame clock
    /// the recording follows.
    /// </summary>
    /// <param name="fromSeconds">The earliest time on the frame clock the warm-up may start, at or after now.</param>
    /// <param name="release">
    /// Asked at the jitter's return to the mark: whether the start went online, or null while its answer is pending, when the
    /// mark holds its finished pose and asks again for each frame.
    /// </param>
    /// <returns>The plan, or null when the finish was already planned.</returns>
    internal FinishPlan? PlanFinish(double fromSeconds, Func<bool?> release)
    {
        FrameClock frames = _frames ?? throw new InvalidOperationException(FrameClockNotStarted);
        lock (_state)
        {
            if (_show.IsReady)
            {
                return null;
            }

            double seconds = Math.Max(fromSeconds, frames.Elapsed.TotalSeconds);
            _show.Ready(seconds, release);
            _statistics.ShowReady(seconds, _show.JitterAt);
            _finishPlan = ++_finishPlans;
            _issuedPlan = new FinishPlan(_show.SoundAt, _show.JitterAt, frames.HostNanoseconds(_show.SoundAt), frames.HostNanoseconds(_show.JitterAt), _finishPlan);
            return _issuedPlan;
        }
    }

    /// <summary>
    /// Withdraws the planned finish of a start's attempt that ended before the thump, so the next attempt's
    /// <see cref="PlanFinish"/> plans its own: the show is no longer ready, its release is never asked again, and the finish's
    /// visual proof (the longest gap on screen and the coin's turn shown) starts again for the next plan.
    /// </summary>
    /// <returns>Whether the finish was withdrawn: false once the jitter has started.</returns>
    internal bool WithdrawFinish()
    {
        lock (_state)
        {
            if (!_show.Withdraw())
            {
                return false;
            }

            Volatile.Write(ref _finishLongestGap, 0);
            Volatile.Write(ref _turnShownFor, long.MinValue);
            _finishPlan = 0;
            return true;
        }
    }

    /// <summary>
    /// Gets the final animation of <paramref name="plan"/> as the start's boundary decides on it: the frames submitted to the
    /// screen, read lock-free on the audio thread.
    /// </summary>
    /// <param name="plan">The finish the boundary is armed for.</param>
    /// <returns>The plan's final animation.</returns>
    internal IFinalAnimation FinalAnimation(FinishPlan plan)
    {
        // Only the plan exactly as it was issued, its schedule and its identity, is shown by the frames laid out for it.
        lock (_state)
        {
            return new PlannedAnimation(this, plan == _issuedPlan ? plan.Plan : 0);
        }
    }

    /// <summary>
    /// Follows the OS Reduce Motion setting (<see cref="MotionPreference"/>) in the orb: off plays the faster mode; on, the
    /// base design, which keeps every motion to 3 a second.
    /// </summary>
    /// <param name="reduced">Whether Reduce Motion is on.</param>
    internal void FollowMotion(bool reduced)
    {
        lock (_state)
        {
            _show.FollowMotion(reduced);
            _stage.FollowMotion(reduced);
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
        lock (_state)
        {
            _window = pixels;
            _pixels = _fixed ?? pixels;
            _points = _fixed ?? points;
        }
    }

    /// <summary>
    /// Main thread: shows a mandatory startup failure while the window stays open, its specific cause in the lower left of
    /// every later frame (<see cref="SceneLayout.StartupFailure"/>) and the title on the window's status path
    /// (<see cref="ShowPendingStatus"/>). Temporary (#335): the Diagnostic Agent replaces this message once brain
    /// connectivity is available.
    /// </summary>
    /// <param name="cause">The specific cause, one sentence.</param>
    /// <param name="title">The window title.</param>
    internal void ShowStartupFailure(string cause, string title)
    {
        lock (_state)
        {
            _startupFailure = cause;
        }

        KeepStatus(title);
    }

    /// <summary>Shows, on the main thread, the status the recording kept for the window's title since the last call.</summary>
    internal void ShowPendingStatus()
    {
        string? status;
        lock (_state)
        {
            status = _pendingStatus;
            _pendingStatus = null;
        }

        if (status is not null)
        {
            ServiceLookup.Get<IWindowFrames>().ShowStatus(status);
        }
    }

    /// <summary>
    /// Copies a borrowed browser frame into a free picture of its layer through the window, on the main thread, and
    /// publishes it as the layer's latest finished picture. Only the picture's hand-over holds the lock; the copy and its
    /// wait do not. When no picture is free the GPU is two frames behind, and the call waits, without the lock, for the frame
    /// that last drew the oldest retiring one.
    /// </summary>
    /// <param name="layer">The frame's layer.</param>
    /// <param name="frame">The callback-borrowed GPU buffer.</param>
    /// <param name="format">The Chromium color type.</param>
    /// <param name="width">The frame's pixel width.</param>
    /// <param name="height">The frame's pixel height.</param>
    /// <param name="visible">The frame's visible rectangle, from <see cref="TryVisible"/>.</param>
    /// <exception cref="BrowserFrameException">The window cannot import the frame, or no picture came free in time.</exception>
    internal void Import(BrowserLayer layer, Handle frame, CefColorType format, int width, int height, SKRect visible)
    {
        LayerPictures pictures = layer == BrowserLayer.Popup ? _popup : _page;
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long started = clock.GetTimestamp();
        int picture = TakeFreePicture(layer, pictures, clock);
        TimeSpan waited = clock.GetElapsedTime(started);
        try
        {
            ServiceLookup.Get<IWindowFrames>().ImportBrowserFrame(layer, picture, frame, format, width, height);
        }
        catch
        {
            lock (_state)
            {
                pictures.Abandon(picture);
            }

            throw;
        }

        TimeSpan imported = clock.GetElapsedTime(started);
        lock (_state)
        {
            pictures.Publish(picture, visible);
            _statistics.Imports++;
            if (_frames is { } frames)
            {
                _statistics.BrowserFrameImported(frames.Elapsed, imported, waited, started);
            }
        }
    }

    /// <summary>
    /// Takes the frame request to Chromium (a begin-frame) of the current 60 Hz slot of the run's frame clock, on the main
    /// thread's own ticks: once per slot, whether or not the frames thread has drawn that slot, so a slow present or
    /// recording on the frames thread never holds back the page's frames. No request is taken before the frame clock starts
    /// or while the window has no visible area, when no frame is drawn either. A request taken is counted on the frame
    /// clock.
    /// </summary>
    /// <returns><see langword="true"/> when the caller is to send the slot's frame request.</returns>
    internal bool TakeBrowserFrameRequest()
    {
        if (_frames is not { } frames)
        {
            return false;
        }

        lock (_state)
        {
            if (!HasVisibleArea)
            {
                return false;
            }
        }

        if (!frames.TryNextSlot(ref _lastRequested, out _, out double seconds))
        {
            return false;
        }

        _statistics.BrowserFrameAsked(TimeSpan.FromSeconds(seconds), ServiceLookup.Get<TimeProvider>().GetTimestamp());
        return true;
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
        lock (_state)
        {
            _popupShown = visible;
            _popupDestination = SKRect.Create(x, y, width, height);
        }
    }

    /// <summary>
    /// Renders the frame of the current 60 Hz slot, unless that slot was rendered or the window has no visible area, and
    /// submits it to the recording at its slot; the screen is skipped for the slot while
    /// two submitted frames are unfinished on the GPU, so a blocked present never costs the
    /// recording a slot. Nothing here waits for the GPU. Each rendered frame's parts are timed, and the interval since the
    /// last rendered frame is kept when it is among the longest (<see cref="FrameStatistics.FrameInterval"/>), and the frame on the
    /// host's timeline (<see cref="FrameStatistics.FrameTimed"/>). Called on the
    /// thread that started the frames.
    /// </summary>
    /// <returns><see langword="true"/> when this call rendered the slot's frame: one tick of the run's frame clock.</returns>
    internal bool Render()
    {
        FrameClock frames = _frames ?? throw new InvalidOperationException(FrameClockNotStarted);
        OrbScene scene = _scene ?? throw new InvalidOperationException("The frames are not drawing.");
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long began = clock.GetTimestamp();
        SceneLayout layout;
        long frameIndex;
        double seconds;
        long turnedFor;
        lock (_state)
        {
            if (!HasVisibleArea || !frames.TryNextFrame(out frameIndex, out seconds))
            {
                return false;
            }

            layout = NextLayout(scene, seconds, out turnedFor);
        }

        IWindowFrames window = ServiceLookup.Get<IWindowFrames>();

        // Slots can pass without a submission. Two frames are outstanding only if the older signal is still pending.
        bool toScreen = window.CompletedFrames > _previousSignaled;
        long accepted = _recording.AcceptedFrames;
        long dropped = _recording.DroppedFrames;
        long renderStart = clock.GetTimestamp();
        window.Present(seconds, in layout, toScreen);
        long recordStart = clock.GetTimestamp();
        double rendered = clock.GetElapsedTime(renderStart, recordStart).TotalMilliseconds;
        _recording.RecordFrame(frameIndex);
        SignalFrame(window, frameIndex);
        long ended = clock.GetTimestamp();
        var timing = new FrameStatistics.FrameTiming(clock.GetElapsedTime(began, renderStart).TotalMilliseconds, rendered, toScreen, clock.GetElapsedTime(recordStart, ended).TotalMilliseconds);
        lock (_state)
        {
            _presented |= toScreen;
            OnScreen(toScreen, frames.HostNanoseconds(seconds), turnedFor);
            _statistics.RenderMilliseconds += rendered;
            _statistics.Frames++;
            _statistics.FrameRendered(TimeSpan.FromSeconds(seconds), _recording.AcceptedFrames - accepted, _recording.DroppedFrames - dropped, toScreen);
        }

        double waiting = 0;
        if (_lastFrame is { } last)
        {
            waiting = clock.GetElapsedTime(last.Ended, began).TotalMilliseconds - _postedWork;
            _statistics.FrameInterval(TimeSpan.FromSeconds(last.Seconds), TimeSpan.FromSeconds(seconds), last.Timing, _postedWork, waiting);
        }

        _statistics.FrameTimed(seconds, began, timing, _postedWork, waiting);

        _lastFrame = (seconds, ended, timing);
        _postedWork = 0;
        return true;
    }

    /// <summary>
    /// Counts posted work the frames thread ran while rendering, toward the interval before its next rendered frame
    /// (<see cref="FrameStatistics.FrameInterval"/>). Called on the thread that started the frames.
    /// </summary>
    /// <param name="took">How long the work ran.</param>
    internal void PostedWorkRan(TimeSpan took) => _postedWork += took.TotalMilliseconds;

    /// <summary>
    /// Draws and presents the latest pictures at the last followed sizes and an orb time of the caller's choosing, outside any frame clock and
    /// unrecorded, as the GPU fixtures read a frame at a chosen moment of the show. Only before the frame clock starts, on
    /// the thread that began drawing.
    /// </summary>
    /// <param name="seconds">The orb's animation time.</param>
    internal void Present(double seconds)
    {
        if (_frames is not null)
        {
            throw new InvalidOperationException("Frames outside the frame clock are drawn only before it starts.");
        }

        OrbScene scene = _scene ?? throw new InvalidOperationException("The frames are not drawing.");
        SceneLayout layout;
        lock (_state)
        {
            layout = NextLayout(scene, seconds, out _);
        }

        IWindowFrames window = ServiceLookup.Get<IWindowFrames>();
        window.Present(seconds, in layout, toScreen: true);
        SignalFrame(window, _lastSignaled + 1);
        lock (_state)
        {
            _presented = true;
        }
    }

    private static BrowserFrameException PictureTimeout(BrowserLayer layer, long frame, TimeSpan timeout) =>
        new(string.Create(CultureInfo.InvariantCulture, $"No {layer} picture came free: the GPU did not finish frame {frame} within {timeout.TotalSeconds:0.###} s (the browser GPU copy timeout)."));

    /// <summary>
    /// Takes a free picture of the layer, waiting without the lock for the GPU to free one when none is, at most as long as
    /// the browser GPU copy timeout (<see cref="BrowserSettings.GpuCopyTimeout"/>, the bound on every browser frame's GPU
    /// wait).
    /// </summary>
    private int TakeFreePicture(BrowserLayer layer, LayerPictures pictures, TimeProvider clock)
    {
        long started = clock.GetTimestamp();
        while (true)
        {
            long? awaited;
            long completed = ServiceLookup.Get<IWindowFrames>().CompletedFrames;
            lock (_state)
            {
                if (pictures.TryTakeFree(completed, out int picture))
                {
                    return picture;
                }

                awaited = pictures.OldestRetiringFrame();
            }

            // The GPU is at least two frames behind: wait for the oldest retiring picture's frame, holding nothing.
            long frame = awaited ?? throw new InvalidOperationException("Every picture of the layer is in use, and none is retiring.");
            TimeSpan timeout = BrowserSettings.GpuCopyTimeout;
            while (ServiceLookup.Get<IWindowFrames>().CompletedFrames <= frame)
            {
                if (clock.GetElapsedTime(started) > timeout)
                {
                    throw PictureTimeout(layer, frame, timeout);
                }

                Task.Delay(PictureWaitPoll, clock).GetAwaiter().GetResult();
            }
        }
    }

    private void SignalFrame(IWindowFrames window, long frame)
    {
        window.SignalFrame(frame);
        _previousSignaled = _lastSignaled;
        _lastSignaled = frame;
    }

    // A frame of the frame clock, under the state's lock: shown on screen, its moment, and during the finish the wait since
    // the one shown before it.
    // A frame reached the screen: the longest gap between frames on screen, and, for a frame laid out with the coin's turns
    // done for the plan that is still current, that plan's turn shown. A frame laid out for a withdrawn plan proves nothing.
    private void OnScreen(bool toScreen, long at, long turnedFor)
    {
        if (!toScreen)
        {
            return;
        }

        long previous = Volatile.Read(ref _onScreenAt);
        if (_show.IsReady && previous != long.MinValue && at - previous > Volatile.Read(ref _finishLongestGap))
        {
            Volatile.Write(ref _finishLongestGap, at - previous);
        }

        if (turnedFor != 0 && turnedFor == _finishPlan)
        {
            Volatile.Write(ref _turnShownFor, turnedFor);
        }

        Volatile.Write(ref _onScreenAt, at);
    }

    private void KeepStatus(string status)
    {
        lock (_state)
        {
            _pendingStatus = status;
        }
    }

    /// <summary>
    /// Picks up each layer's latest finished picture and lays out the frame; under the lock, so no GPU call. Gives the plan the
    /// frame shows the coin's turns done for, or 0.
    /// </summary>
    private SceneLayout NextLayout(OrbScene scene, double seconds, out long turnedFor)
    {
        _page.PickUp(_lastSignaled);
        _popup.PickUp(_lastSignaled);

        // The scene covers the whole composition, which the window shows fitted into its drawable.
        SKSizeI size = _points;
        bool anyDown = ServiceLookup.Get<IStatus>().AnyDown;
        OrbPose pose = _stage.Advance(seconds, anyDown, ServiceLookup.Get<OrbStack>());
        _drawnSeconds = seconds;
        turnedFor = _show.IsReady && pose.CoinTurns >= BootShow.CoinTurns ? _finishPlan : 0;
        NoteOrbChange();

        // From the moment a part goes Down until the orb is back to normal, the orb keeps the slot it was shown in: the page
        // reloads after a graphics restart and reports passing slots as it lays out again (the orb in the middle of a page
        // with no panel yet), which would carry the orb out of its place just as Degraded goes in.
        bool holding = (anyDown || _stage.Degraded) && _shownSlot is not null;
        SKRect? slot = holding ? _shownSlot : _orbSlot ?? _layout.NoneOrbSlot(size);
        SKRect? area = holding ? _shownArea : _orbArea ?? _layout.NoneOrbArea(size);
        _shownSlot = slot;
        _shownArea = area;

        // The main camera draws the orb in its slot grown by its zoom, inside the orb's area.
        SKRect? drawn = slot is { } placed ? ServiceLookup.Get<MainCamera>().View(seconds, placed, area ?? placed) : null;
        return new SceneLayout(
            scene,
            size,
            SKRect.Create(_pixels.Width, _pixels.Height),
            _window,
            drawn,
            _page.OnScreen,
            _popupShown ? _popup.OnScreen : null,
            _popupDestination,
            pose)
        {
            StartupFailure = _startupFailure,
        };
    }

    /// <summary>
    /// Writes one run-output line, with its time on the run's clock, each time the orb goes Degraded and each time it has
    /// come back: <c>orb state=degraded ms=...</c> and <c>orb state=normal ms=...</c>.
    /// </summary>
    private void NoteOrbChange()
    {
        if (_stage.Degraded == _degraded)
        {
            return;
        }

        _degraded = _stage.Degraded;
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"orb state={(_degraded ? "degraded" : "normal")} ms={ServiceLookup.Get<IRunClock>().Milliseconds}"));
    }

    /// <summary>
    /// The final animation of one plan, read from the frames thread's notes: <see cref="_onScreenAt"/> is the frame clock's
    /// moment of the latest frame the frames thread laid out and submitted to the screen (window.Present with the screen
    /// on), which says nothing of the GPU or the display beyond that submission; two slots behind the decision is the frame
    /// being drawn and the one being submitted, so the animation was being drawn up to the decision. Which pose was drawn is
    /// <see cref="TurnShown"/>: a frame submitted to the screen laid out this plan's coin turn finished.
    /// </summary>
    private sealed class PlannedAnimation(DesktopFrames frames, long plan) : IFinalAnimation
    {
        public bool TurnShown => Volatile.Read(ref frames._turnShownFor) == plan;

        public long BehindNanoseconds =>
            Volatile.Read(ref frames._onScreenAt) is var at && at != long.MinValue
                ? FrameClock.Nanoseconds(ServiceLookup.Get<TimeProvider>().GetTimestamp()) - at
                : long.MaxValue;

        public long LongestGapNanoseconds => Volatile.Read(ref frames._finishLongestGap);

        public long AllowedBehindNanoseconds => FinalAnimationSlots * 1_000_000_000L / (frames._frames?.FramesPerSecond ?? FrameClock.DefaultFramesPerSecond);
    }
}
