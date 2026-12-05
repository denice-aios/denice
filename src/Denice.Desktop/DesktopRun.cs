// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Failures;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.Desktop;

/// <summary>
/// The one desktop run loop on every OS, over the OS's <see cref="IDesktopHost"/>. It owns the run's order and its rules:
/// refusing a run while a prior one's window is still retained; start order window, encoder, first frame, mixer, page
/// speech, browser (its viewport the window's content in points); the frames rendered at 60 Hz through
/// <see cref="DesktopFrames"/> on their own thread (<see cref="FrameThread"/>) from the first frame, so the orb plays while
/// the browser starts; the loop (iteration scope, OS events, browser pump, graphics and frame failures rethrown, the page and
/// the frames following the window's size, the orb's slot and the motion preference, the recording's status shown, the page
/// follower and the readiness it gives the boot show, the duration or an end asked from code, the browser asked for its
/// next frame after each rendered one, a 1 ms delay); the boot show's sound played through the OS's mixer; stop order
/// rendering stop, session stop, recording intake stop, browser close within ten seconds, CEF shutdown, recording finish,
/// page speech stop, and the frames thread, mixer and window released only once the browser has closed; and exit code 1
/// when the window's release failed. Chromium's paint and audio callbacks reach it as the browser's frame and audio sinks;
/// the recording's share of them runs on the frames thread, the recording's one thread.
/// </summary>
internal sealed class DesktopRun : IPlatformDesktop, IPlatformBrowserFrameSink, IPlatformBrowserAudioSink
{
    private static readonly TimeSpan BrowserCloseTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(1);
    private readonly IDesktopHost _host;
    private readonly Func<DesktopFrames, TimeProvider, IFrameRunner> _frameRunners;
    private readonly RecordingPipeline _recording = RecordingPipeline.Create();
    private readonly FrameStatistics _statistics = FrameStatistics.Create();
    private readonly ICallbackFailures _graphics = CallbackFailures.Create();
    private IDesktopWindow? _window;
    private DesktopFrames? _frames;
    private IFrameRunner? _frameThread;
    private SKSizeI _viewport;

    private DesktopRun(IDesktopHost host, Func<DesktopFrames, TimeProvider, IFrameRunner> frameRunners)
    {
        _host = host;
        _frameRunners = frameRunners;
    }

    /// <inheritdoc />
    public string? LastRecordingError => _recording.RecordingError;

    /// <inheritdoc />
    public string? LastAudioError => _recording.AudioError;

    /// <inheritdoc />
    public string LastFrameStatistics => _statistics.Describe(LastAudioError);

    private IPlatformBrowser Browser => _host.Browser;

    /// <inheritdoc />
    public int Run(IApplicationSession application, IStartupTimeline startup, string? recordingPath, double? durationSeconds, IRunControl control, TimeProvider clock, string browserCachePath, int browserDebugPort, TimeSpan browserGpuCopyTimeout)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(startup);
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(clock);
        if (_window is not null)
        {
            throw new InvalidOperationException("A prior desktop run has not finished shutdown: its browser did not close.");
        }

        _recording.Reset();
        _graphics.Reset();
        _statistics.Reset();
        bool browserStartAttempted = false;
        bool completed = false;
        int exitCode;
        try
        {
            IDesktopWindow window = _host.OpenWindow(OrbScene.Width, OrbScene.Height, _graphics, browserGpuCopyTimeout, clock);
            _window = window;
            _statistics.Renderer = window.Renderer;
            DesktopFrames frames = DesktopFrames.Create(window, _recording, _statistics, startup, clock, BootShow.Create(_host.PlaySound, startup));
            _frames = frames;
            IFrameRunner frameThread = StartFrames(window, frames, recordingPath, clock);

            // The browser's audio output plays before CEF loads, so Chromium's first stream is pulled from its first sample.
            // An output that cannot start ends the run with its error. From the mixer's start its packets, placed where they
            // were produced, define the recording's audio (MixerStarted).
            _host.StartAudio(clock);
            frameThread.Invoke(_recording.MixerStarted);

            // Page speech, when the OS serves it, is up before the browser starts.
            _host.Speech.Start(application, clock);
            browserStartAttempted = true;
            _viewport = window.PointSize;
            Browser.Start(application.StartupPage, _viewport.Width, _viewport.Height, this, this, browserCachePath, browserDebugPort);
            RunFrames(window, frames, frameThread, new ApplicationPageFollower(application, Browser, startup, clock), durationSeconds, control, clock);
            StopFrames(frameThread, application);
            completed = true;
        }
        finally
        {
            // A run that threw failed; the start's timeline ignores it once the start is over.
            if (!completed)
            {
                startup.Failed();
            }

            _frameThread?.StopRendering();
            application.RequestStop();
            CloseBrowserAndFinishRecording(browserStartAttempted, clock);

            // After CEF shutdown: page speech is detached, closing its connections, before the mixer it plays through.
            _host.Speech.Stop();
            exitCode = Release();
        }

        return exitCode;
    }

    /// <inheritdoc />
    public void OnAcceleratedFrame(scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
    {
        // Checked conditions are recorded without being thrown; the frame loop rethrows the first failure.
        if (!DesktopFrames.TryVisible(width, height, visibleX, visibleY, visibleWidth, visibleHeight, out SKRect visible))
        {
            _ = _graphics.Record(CallbackSites.BrowserFrame, new BrowserFrameException("CEF supplied a visible rectangle outside its GPU frame."));
            return;
        }

        if (_frames is not { } frames)
        {
            _ = _graphics.Record(CallbackSites.BrowserFrame, new BrowserFrameException("The desktop's GPU import is unavailable."));
            return;
        }

        try
        {
            frames.Import(popup ? BrowserLayer.Popup : BrowserLayer.Page, in buffer, format, width, height, visible);
        }
        catch (Exception error) when (_graphics.Record(CallbackSites.BrowserFrame, error))
        {
            // A managed exception must not unwind into Chromium; the frame loop rethrows it.
        }
    }

    /// <inheritdoc />
    public void OnPopup(bool visible, int x, int y, int width, int height) => _frames?.Popup(visible, x, y, width, height);

    /// <inheritdoc />
    public void OnAudioStarted(int channels, int sampleRate) => OnRecordingThread(() => _recording.AudioStarted(channels, sampleRate));

    /// <inheritdoc />
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts)
    {
        // The packet is borrowed for this call: the recording's thread takes a copy.
        float[] samples = planarSamples.ToArray();
        OnRecordingThread(() =>
        {
            _frames?.AudioArrived(frames);
            _recording.AudioPacket(samples, frames, pts);
        });
    }

    /// <inheritdoc />
    public void OnAudioSilentThrough(long pts) => OnRecordingThread(() =>
    {
        _frames?.SilenceMarked(pts);
        _recording.AudioSilentThrough(pts);
    });

    /// <inheritdoc />
    public void OnAudioStopped() => OnRecordingThread(_recording.AudioStopped);

    /// <inheritdoc />
    public void OnAudioError(string message) => OnRecordingThread(() => _recording.AudioFailed(message));

    /// <summary>Creates the desktop over an OS's host; called only by that OS's PlatformServices.</summary>
    /// <param name="host">The OS's window, encoder, browser, mixer and page speech.</param>
    /// <returns>The desktop capability.</returns>
    internal static IPlatformDesktop Create(IDesktopHost host) => Create(host, FrameThread.Create);

    /// <summary>Creates the desktop over an OS's host with the frames rendered by the given runner.</summary>
    /// <param name="host">The OS's window, encoder, browser, mixer and page speech.</param>
    /// <param name="frameRunners">Creates the run's frame runner over its frames and clock.</param>
    /// <returns>The desktop capability.</returns>
    internal static IPlatformDesktop Create(IDesktopHost host, Func<DesktopFrames, TimeProvider, IFrameRunner> frameRunners)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(frameRunners);
        return new DesktopRun(host, frameRunners);
    }

    /// <summary>
    /// Starts the frame clock on the frames thread with the optional encoder at the window's even pixel size, created before
    /// the browser starts so the run's frame timeline starts with it, and renders the first frame; the frames thread renders
    /// every slot after.
    /// </summary>
    /// <remarks>An encoder that cannot start, its audio track included, ends the run with its error.</remarks>
    /// <returns>The frames thread, rendering.</returns>
    private IFrameRunner StartFrames(IDesktopWindow window, DesktopFrames frames, string? recordingPath, TimeProvider clock)
    {
        IFrameRunner frameThread = _frameRunners(frames, clock);
        _frameThread = frameThread;
        if (recordingPath is null)
        {
            frameThread.StartFrames(null);
            return frameThread;
        }

        SKSizeI size = EncoderSize.Even(window.PixelSize);
        _statistics.RecordingSize = size;
        frameThread.StartFrames(() => _host.CreateEncoder(window, recordingPath, size, clock));
        return frameThread;
    }

    /// <summary>
    /// Ends the run's frames: rendering stops, then the session stops before the browser closes, so no retry navigates after
    /// close, and the recording takes no more audio; one with no video frame failed to start.
    /// </summary>
    private void StopFrames(IFrameRunner frameThread, IApplicationSession application)
    {
        frameThread.StopRendering();
        application.RequestStop();
        frameThread.Invoke(_recording.StopIntake);
    }

    /// <summary>Runs recording work on the recording's thread, the frames thread, without waiting; before it starts, here.</summary>
    private void OnRecordingThread(Action work)
    {
        if (_frameThread is { } frames)
        {
            frames.Post(work);
        }
        else
        {
            work();
        }
    }

    private void RunFrames(IDesktopWindow window, DesktopFrames frames, IFrameRunner frameThread, ApplicationPageFollower follower, double? durationSeconds, IRunControl control, TimeProvider clock)
    {
        while (window.IsOpen && !Browser.IsClosed)
        {
            using (window.BeginIteration())
            {
                window.PumpEvents(Browser);
                Browser.Pump();
                _graphics.ThrowIfFailed();
                frameThread.ThrowIfFailed();
                if (!window.IsOpen)
                {
                    break;
                }

                FollowWindow(window, frames);
                frames.ShowPendingStatus();
                follower.Tick(frames.HasPage);
                if (follower.FirstApplicationReady.HasValue)
                {
                    frames.Ready();
                }

                // The run's normal break point: the duration has passed, or code asked the run to end.
                if (control.EndRequested || (follower.FirstApplicationReady is { } ready && durationSeconds.HasValue && clock.GetElapsedTime(ready).TotalSeconds >= durationSeconds.Value))
                {
                    break;
                }

                // One frame clock: each tick the frames thread rendered asks the browser for its next frame. The pump of a
                // later iteration delivers that frame and the orb slot its page reported in it, both shown on a later tick.
                if (frameThread.TakeRendered())
                {
                    Browser.BeginFrame();
                    frames.BrowserFrameAsked();
                }
            }

            Task.Delay(PumpInterval, clock).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Keeps the page's viewport at the window's content size in points (one CSS pixel is one point), resizing the browser
    /// when the window's size changes; gives the frames the window's size, read here on the main thread; draws the orb where
    /// the page last reported its slot; and plays the boot show in the motion the page reports.
    /// </summary>
    private void FollowWindow(IDesktopWindow window, DesktopFrames frames)
    {
        SKSizeI points = window.PointSize;
        frames.FollowWindow(window.PixelSize, points);
        if (points != _viewport && points.Width > 0 && points.Height > 0)
        {
            _viewport = points;
            Browser.Resize(points.Width, points.Height);
        }

        frames.OrbSlot = Browser.OrbSlot;
        frames.FollowMotion(Browser.ReducedMotion);
    }

    /// <summary>
    /// Closes and shuts down a browser whose start was attempted, then finalizes the recording. After CEF shutdown no browser
    /// audio packet can arrive; Chromium's audio reaches the recording only through this thread's browser pump, so a browser
    /// that did not close cannot deliver one either, and the recording is still finalized.
    /// </summary>
    private void CloseBrowserAndFinishRecording(bool browserStartAttempted, TimeProvider clock)
    {
        try
        {
            if (browserStartAttempted)
            {
                CloseBrowser(clock);
                Browser.Shutdown();
            }
        }
        finally
        {
            FinishRecording();
        }
    }

    /// <summary>Requests the browser's close and pumps until it closes; fails after ten seconds.</summary>
    /// <exception cref="IOException">Chromium did not close in time.</exception>
    private void CloseBrowser(TimeProvider clock)
    {
        if (Browser.IsClosed)
        {
            return;
        }

        Browser.RequestClose();
        long closing = clock.GetTimestamp();
        while (!Browser.IsClosed && clock.GetElapsedTime(closing) < BrowserCloseTimeout)
        {
            if (_window is { } window)
            {
                using (window.BeginIteration())
                {
                    window.PumpEvents(Browser);
                    Browser.Pump();
                }
            }
            else
            {
                Browser.Pump();
            }

            Task.Delay(PumpInterval, clock).GetAwaiter().GetResult();
        }

        if (!Browser.IsClosed)
        {
            throw new IOException("Chromium did not close within ten seconds; the desktop's graphics and audio remain retained.");
        }
    }

    /// <summary>
    /// Finalizes the recording on its thread, the frames thread, with the window's GPU for the held frames; its failure
    /// becomes the recording error. The statistics keep its counts.
    /// </summary>
    private void FinishRecording()
    {
        if (_frameThread is { } frameThread && _frames is { } frames)
        {
            frameThread.Invoke(() => frames.WithGpu(_recording.Finish));
        }
        else
        {
            _recording.Finish();
        }

        _statistics.CapturedVideoFrames = _recording.AcceptedFrames;
        _statistics.EncodedVideoFrames = _recording.EncodedFrames;
        _statistics.DroppedVideoFrames = _recording.DroppedFrames;
        _statistics.CaptureMilliseconds = _recording.CaptureMilliseconds;
        _statistics.HeldMilliseconds = _recording.HeldMilliseconds;
        _statistics.DropTrace = [.. _recording.DropTrace];
    }

    /// <summary>
    /// Releases the mixer, the frames and the window once the browser has closed: native callbacks retain them until then,
    /// so a browser that did not close leaves them retained, and the next run is refused.
    /// </summary>
    /// <returns>1 when the window's native release reported an error, otherwise 0.</returns>
    private int Release()
    {
        if (!Browser.IsClosed)
        {
            return 0;
        }

        // Only after CEF shutdown: no Chromium stream can still call into the mixer.
        _host.ReleaseAudio();
        _frameThread?.Dispose();
        _frameThread = null;
        _frames?.Dispose();
        _frames = null;
        bool releaseFailed = false;
        if (_window is { } window)
        {
            window.Dispose();
            releaseFailed = window.ReleaseFailed;
            _window = null;
        }

        return releaseFailed ? 1 : 0;
    }
}
