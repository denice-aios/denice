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
/// speech, browser (its viewport the window's content in points); the loop (iteration scope, OS events, browser pump,
/// graphics failures rethrown, the page following the window's size and reporting the orb's slot and motion preference, the
/// page follower and the readiness it gives the boot show, the duration or an end asked from code, the 60 Hz render through
/// <see cref="DesktopFrames"/>, a 1 ms delay); the boot show's sound played through the OS's mixer; stop order session stop, recording
/// intake stop, browser close within ten seconds, CEF shutdown, recording finish, page speech stop, and the mixer and
/// window released only once the browser has closed; and exit code 1 when the window's release failed. Chromium's paint
/// and audio callbacks reach it as the browser's frame and audio sinks.
/// </summary>
internal sealed class DesktopRun : IPlatformDesktop, IPlatformBrowserFrameSink, IPlatformBrowserAudioSink
{
    private static readonly TimeSpan BrowserCloseTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(1);
    private readonly IDesktopHost _host;
    private readonly RecordingPipeline _recording = RecordingPipeline.Create();
    private readonly FrameStatistics _statistics = FrameStatistics.Create();
    private readonly ICallbackFailures _graphics = CallbackFailures.Create();
    private IDesktopWindow? _window;
    private DesktopFrames? _frames;
    private SKSizeI _viewport;

    private DesktopRun(IDesktopHost host) => _host = host;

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
            _frames = DesktopFrames.Create(window, _recording, _statistics, startup, clock, BootShow.Create(_host.PlaySound, startup));
            StartFrames(window, _frames, recordingPath, clock);

            // The browser's audio output plays before CEF loads, so Chromium's first stream is pulled from its first sample.
            // An output that cannot start ends the run with its error. From the mixer's start its packets, placed where they
            // were produced, define the recording's audio (MixerStarted).
            _host.StartAudio(clock);
            _recording.MixerStarted();

            // Page speech, when the OS serves it, is up before the browser starts.
            _host.Speech.Start(application, clock);
            browserStartAttempted = true;
            _viewport = window.PointSize;
            Browser.Start(application.StartupPage, _viewport.Width, _viewport.Height, this, this, browserCachePath, browserDebugPort);
            RunFrames(window, _frames, new ApplicationPageFollower(application, Browser, startup, clock), durationSeconds, control, clock);

            // Stop the session before the browser closes, so no retry navigates after close. The run's frames have ended:
            // the recording takes no more audio, and one with no video frame failed to start.
            application.RequestStop();
            _recording.StopIntake();
            completed = true;
        }
        finally
        {
            // A run that threw failed; the start's timeline ignores it once the start is over.
            if (!completed)
            {
                startup.Failed();
            }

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
    public void OnAudioStarted(int channels, int sampleRate) => _recording.AudioStarted(channels, sampleRate);

    /// <inheritdoc />
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts) => _recording.AudioPacket(planarSamples, frames, pts);

    /// <inheritdoc />
    public void OnAudioStopped() => _recording.AudioStopped();

    /// <inheritdoc />
    public void OnAudioError(string message) => _recording.AudioFailed(message);

    /// <summary>Creates the desktop over an OS's host; called only by that OS's PlatformServices.</summary>
    /// <param name="host">The OS's window, encoder, browser, mixer and page speech.</param>
    /// <returns>The desktop capability.</returns>
    internal static IPlatformDesktop Create(IDesktopHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new DesktopRun(host);
    }

    /// <summary>
    /// Starts the frame clock with the optional encoder at the window's even pixel size, created before the browser starts so
    /// the run's frame timeline starts with it, and renders the first frame.
    /// </summary>
    /// <remarks>An encoder that cannot start, its audio track included, ends the run with its error.</remarks>
    private void StartFrames(IDesktopWindow window, DesktopFrames frames, string? recordingPath, TimeProvider clock)
    {
        if (recordingPath is null)
        {
            frames.Start(null);
            return;
        }

        SKSizeI size = EncoderSize.Even(window.PixelSize);
        _statistics.RecordingSize = size;
        frames.Start(() => _host.CreateEncoder(window, recordingPath, size, clock));
    }

    private void RunFrames(IDesktopWindow window, DesktopFrames frames, ApplicationPageFollower follower, double? durationSeconds, IRunControl control, TimeProvider clock)
    {
        while (window.IsOpen && !Browser.IsClosed)
        {
            using (window.BeginIteration())
            {
                window.PumpEvents(Browser);
                Browser.Pump();
                _graphics.ThrowIfFailed();
                if (!window.IsOpen)
                {
                    break;
                }

                FollowWindow(window, frames);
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

                // One frame clock: each rendered tick asks the browser for its next frame. The pump of a later
                // iteration delivers that frame and the orb slot its page reported in it, both shown on the next tick.
                if (frames.Render())
                {
                    Browser.BeginFrame();
                }
            }

            Task.Delay(PumpInterval, clock).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Keeps the page's viewport at the window's content size in points (one CSS pixel is one point), resizing the browser
    /// when the window's size changes, draws the orb where the page last reported its slot, and plays the boot show in the
    /// motion the page reports.
    /// </summary>
    private void FollowWindow(IDesktopWindow window, DesktopFrames frames)
    {
        SKSizeI points = window.PointSize;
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

    /// <summary>Finalizes the recording; its failure becomes the recording error. The statistics keep its counts.</summary>
    private void FinishRecording()
    {
        _recording.Finish();
        _statistics.CapturedVideoFrames = _recording.AcceptedFrames;
        _statistics.EncodedVideoFrames = _recording.EncodedFrames;
        _statistics.DroppedVideoFrames = _recording.DroppedFrames;
        _statistics.CaptureMilliseconds = _recording.CaptureMilliseconds;
        _statistics.HeldMilliseconds = _recording.HeldMilliseconds;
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
