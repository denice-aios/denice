// Copyright (c) Denice.ai. All rights reserved.

using System.Drawing;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.Desktop;

/// <summary>
/// The one desktop run loop on every OS, over the OS's registered window (<see cref="IDesktopWindow"/>), encoder
/// (<see cref="IVideoEncoder"/>), mixer output and browser parts, each got from the lookup where it is used. It owns the
/// run's order and its rules:
/// refusing a run while a prior one's window is still retained; start order window, encoder, first frame, mixer, page
/// speech, browser (its viewport the scene: the window's content in points, or for a run recorded at a fixed size that
/// size, which the window then shows fitted and which never follows the window); the frames rendered at 60 Hz through
/// <see cref="DesktopFrames"/> on their own thread (<see cref="FrameThread"/>) from the first frame, so the orb plays while
/// the browser starts; the loop (iteration scope, OS events, browser pump, graphics and frame failures rethrown, the page and
/// the frames following the window's size, the orb's slot and the motion preference, the recording's status shown, the page
/// follower and the readiness it gives the boot show, the duration or an end asked from code, the browser asked for its
/// next frame after each rendered one, a 1 ms delay); the boot show's sound played through the browser mixer; stop order
/// rendering stop, session stop, recording intake stop, browser close within ten seconds, recording finish, then, once the
/// caller has written the run's results (<see cref="Shutdown"/>), CEF shutdown, page speech stop, and the frames thread,
/// mixer and window released only once the browser has closed; and exit code 1 when the window's release failed. Chromium's
/// paint and audio callbacks reach it as the browser's frame and audio sinks; the recording's share of them runs on the
/// frames thread, the recording's one thread.
/// </summary>
internal sealed class DesktopRun : IPlatformDesktop, IPlatformBrowserFrameSink, IPlatformBrowserAudioSink
{
    private static readonly TimeSpan BrowserCloseTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(1);
    private readonly RecordingPipeline _recording = RecordingPipeline.Create();
    private readonly FrameStatistics _statistics = FrameStatistics.Create();
    private readonly CallbackFailures _graphics = new();
    private bool _windowRetained;
    private bool _shutdownPending;
    private bool _browserStarted;
    private DesktopFrames? _frames;
    private SKSizeI _viewport;

    /// <summary>
    /// Initializes a new instance of the <see cref="DesktopRun"/> class: the process's one desktop, made only in the
    /// assembly's Register method.
    /// </summary>
    internal DesktopRun()
    {
    }

    /// <inheritdoc />
    public string? LastRecordingError => _recording.RecordingError;

    /// <inheritdoc />
    public string? LastAudioError => _recording.AudioError;

    /// <inheritdoc />
    public string LastFrameStatistics => _statistics.Describe(LastAudioError);

    /// <inheritdoc />
    public int Run(IApplicationSession application, IStartupTimeline startup, string? recordingPath, double? durationSeconds, IRunControl control, TimeProvider clock, string browserCachePath, int browserDebugPort, TimeSpan browserGpuCopyTimeout, Size? recordingSize)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(startup);
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(clock);
        if (_windowRetained || _shutdownPending)
        {
            throw new InvalidOperationException("A prior desktop run has not finished shutdown: its browser did not close, or it was not shut down.");
        }

        _shutdownPending = true;
        _recording.Reset();
        _graphics.Reset();
        _statistics.Reset();
        bool browserStartAttempted = false;
        bool completed = false;
        try
        {
            IDesktopWindow window = OpenWindow(browserGpuCopyTimeout);
            DesktopFrames frames = DesktopFrames.Create(window, _recording, _statistics, BootShow.Create(), Composition(recordingPath, recordingSize), browserGpuCopyTimeout);
            _frames = frames;
            IFrameRunner frameThread = StartFrames(frames, recordingPath);
            ReportFirstFrame(frames, startup);

            // The browser's audio output plays before CEF loads, so Chromium's first stream is pulled from its first sample.
            // An output that cannot start ends the run with its error. From the mixer's start its packets, placed where they
            // were produced, define the recording's audio (MixerStarted).
            ServiceLookup.Get<BrowserMixer>().Start(clock);
            frameThread.Invoke(_recording.MixerStarted);

            // Page speech, when the OS serves it, is up before the browser starts.
            ServiceLookup.Get<IPageSpeech>().Start(application, clock);
            browserStartAttempted = true;
            _browserStarted = true;
            _viewport = frames.Scene;
            ServiceLookup.Get<IPlatformBrowser>().Start(application.StartupPage, _viewport.Width, _viewport.Height, browserCachePath, browserDebugPort);
            RunFrames(window, frames, frameThread, application, startup, durationSeconds, control, clock);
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

            StopRendering();

            application.RequestStop();
            CloseBrowserAndFinishRecording(browserStartAttempted, clock);
        }

        return 0;
    }

    /// <inheritdoc />
    public int Shutdown()
    {
        if (!_shutdownPending || !ServiceLookup.Get<IPlatformBrowser>().IsClosed)
        {
            return 0;
        }

        _shutdownPending = false;
        if (_browserStarted)
        {
            _browserStarted = false;
            ServiceLookup.Get<IPlatformBrowser>().Shutdown();
        }

        // After CEF shutdown: page speech is detached, closing its connections, before the mixer it plays through.
        ServiceLookup.Get<IPageSpeech>().Stop();
        return Release();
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

    /// <summary>Reports the first presented frame to the start's timeline, once one has been presented.</summary>
    private static bool ReportFirstFrame(DesktopFrames frames, IStartupTimeline startup)
    {
        if (!frames.Presented)
        {
            return false;
        }

        startup.FirstFrame();
        return true;
    }

    /// <summary>The fixed composition of a run recorded at a fixed size; any other run follows the window.</summary>
    private static SKSizeI? Composition(string? recordingPath, Size? recordingSize) =>
        recordingPath is not null && recordingSize is { } size ? new SKSizeI(size.Width, size.Height) : null;

    /// <summary>Stops the frames thread's rendering, when it was opened.</summary>
    private static void StopRendering()
    {
        if (ServiceLookup.Get<IFrameRunner>() is { IsOpen: true } runner)
        {
            runner.StopRendering();
        }
    }

    /// <summary>Runs recording work on the recording's thread, the frames thread, without waiting; before it starts, here.</summary>
    private static void OnRecordingThread(Action work)
    {
        if (ServiceLookup.Get<IFrameRunner>() is { IsOpen: true } frames)
        {
            frames.Post(work);
        }
        else
        {
            work();
        }
    }

    /// <summary>Opens the registered window at the scene's size; it stays retained until the browser has closed.</summary>
    private IDesktopWindow OpenWindow(TimeSpan browserGpuCopyTimeout)
    {
        IDesktopWindow window = ServiceLookup.Get<IDesktopWindow>();
        window.Open(OrbScene.Width, OrbScene.Height, _graphics, browserGpuCopyTimeout);
        _windowRetained = true;
        _statistics.Renderer = window.Renderer;
        return window;
    }

    /// <summary>
    /// Starts the frame clock on the frames thread with the optional encoder at the composition's even pixel size, created before
    /// the browser starts so the run's frame timeline starts with it, and renders the first frame; the frames thread renders
    /// every slot after.
    /// </summary>
    /// <remarks>An encoder that cannot start, its audio track included, ends the run with its error.</remarks>
    /// <returns>The frames thread, rendering.</returns>
    private IFrameRunner StartFrames(DesktopFrames frames, string? recordingPath)
    {
        IFrameRunner frameThread = ServiceLookup.Get<IFrameRunner>();
        frameThread.Open(frames);
        if (recordingPath is null)
        {
            frameThread.StartFrames(null);
            return frameThread;
        }

        SKSizeI size = EncoderSize.Even(frames.Composition);
        _statistics.RecordingSize = size;
        frameThread.StartFrames(() =>
        {
            IVideoEncoder encoder = ServiceLookup.Get<IVideoEncoder>();
            encoder.Start(recordingPath, size);
            return encoder;
        });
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

    private void RunFrames(IDesktopWindow window, DesktopFrames frames, IFrameRunner frameThread, IApplicationSession application, IStartupTimeline startup, double? durationSeconds, IRunControl control, TimeProvider clock)
    {
        var follower = new ApplicationPageFollower();
        bool firstFrameReported = ReportFirstFrame(frames, startup);
        bool showFinishedReported = false;

        // THROWAWAY (probe/ask-spacing): a rendered tick's ask waits until this long has passed since the last ask.
        double spacing = double.TryParse(ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_PROBE_ASK_SPACING_MS"), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;
        long lastAsk = 0;
        bool owed = false;
        while (window.IsOpen && !ServiceLookup.Get<IPlatformBrowser>().IsClosed)
        {
            using (window.BeginIteration())
            {
                window.PumpEvents(frames.Fit);
                ServiceLookup.Get<IPlatformBrowser>().Pump();
                _graphics.ThrowIfFailed();
                frameThread.ThrowIfFailed();
                if (!window.IsOpen)
                {
                    break;
                }

                FollowWindow(window, frames);
                frames.ShowPendingStatus();
                firstFrameReported = firstFrameReported || ReportFirstFrame(frames, startup);
                if (!showFinishedReported && frames.ShowFinished)
                {
                    showFinishedReported = true;
                    startup.ShowFinished();
                }

                follower.Tick(frames.HasPage, application, startup);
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
                owed |= frameThread.TakeRendered();
                if (owed && (lastAsk == 0 || clock.GetElapsedTime(lastAsk).TotalMilliseconds >= spacing))
                {
                    owed = false;
                    lastAsk = clock.GetTimestamp();
                    ServiceLookup.Get<IPlatformBrowser>().BeginFrame();
                    frames.BrowserFrameAsked();
                }
            }

            Task.Delay(PumpInterval, clock).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Gives the frames the window's size, read here on the main thread; keeps the page's viewport at the frames' scene (one
    /// CSS pixel is one point), resizing the browser when the scene follows a change of the window's size; draws the orb where
    /// the page last reported its slot; and plays the boot show in the motion the page reports.
    /// </summary>
    private void FollowWindow(IDesktopWindow window, DesktopFrames frames)
    {
        frames.FollowWindow(window.PixelSize, window.PointSize);
        SKSizeI scene = frames.Scene;
        if (scene != _viewport && scene.Width > 0 && scene.Height > 0)
        {
            _viewport = scene;
            ServiceLookup.Get<IPlatformBrowser>().Resize(scene.Width, scene.Height);
        }

        frames.OrbSlot = ServiceLookup.Get<IPlatformBrowser>().OrbSlot;
        frames.FollowMotion(ServiceLookup.Get<IPlatformBrowser>().ReducedMotion);
    }

    /// <summary>
    /// Closes a browser whose start was attempted and waits until it has closed, then finalizes the recording, all before CEF
    /// shuts down (<see cref="Shutdown"/>): the finished MP4 and the run's results must not depend on CEF surviving its own
    /// shutdown, whose ten-second teardown watchdog ends the process (exit 2) when a busy Mac slows its profile writes. Closing
    /// the page stops its audio: Chromium's audio reaches the recording only through this thread's browser pump, which does
    /// not run between the close and the finish, and the finished recording takes no packet the pump or CEF's shutdown hands
    /// over after it. A browser that did not close cannot deliver one either, and the recording is still finalized.
    /// </summary>
    private void CloseBrowserAndFinishRecording(bool browserStartAttempted, TimeProvider clock)
    {
        try
        {
            if (browserStartAttempted)
            {
                CloseBrowser(clock);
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
        if (ServiceLookup.Get<IPlatformBrowser>().IsClosed)
        {
            return;
        }

        ServiceLookup.Get<IPlatformBrowser>().RequestClose();
        long closing = clock.GetTimestamp();
        while (!ServiceLookup.Get<IPlatformBrowser>().IsClosed && clock.GetElapsedTime(closing) < BrowserCloseTimeout)
        {
            if (_windowRetained)
            {
                IDesktopWindow window = ServiceLookup.Get<IDesktopWindow>();
                using (window.BeginIteration())
                {
                    window.PumpEvents(_frames?.Fit ?? SceneFit.FollowsWindow);
                    ServiceLookup.Get<IPlatformBrowser>().Pump();
                }
            }
            else
            {
                ServiceLookup.Get<IPlatformBrowser>().Pump();
            }

            Task.Delay(PumpInterval, clock).GetAwaiter().GetResult();
        }

        if (!ServiceLookup.Get<IPlatformBrowser>().IsClosed)
        {
            throw new IOException("Chromium did not close within ten seconds; the desktop's graphics and audio remain retained.");
        }
    }

    /// <summary>
    /// Finalizes the recording on its thread, the frames thread, where the window's draw context is bound; its failure
    /// becomes the recording error. The statistics keep its counts.
    /// </summary>
    private void FinishRecording()
    {
        if (ServiceLookup.Get<IFrameRunner>() is { IsOpen: true } frameThread && _frames is not null)
        {
            frameThread.Invoke(_recording.Finish);
        }
        else
        {
            _recording.Finish();
        }

        _statistics.CapturedVideoFrames = _recording.AcceptedFrames;
        _statistics.DroppedVideoFrames = _recording.DroppedFrames;
        _statistics.CaptureMilliseconds = _recording.CaptureMilliseconds;
        _statistics.DropTrace = [.. _recording.DropTrace];
    }

    /// <summary>
    /// Releases the mixer, the frames and the window once the browser has closed: native callbacks retain them until then,
    /// so a browser that did not close leaves them retained, and the next run is refused.
    /// </summary>
    /// <returns>1 when the window's native release reported an error, otherwise 0.</returns>
    private int Release()
    {
        if (!ServiceLookup.Get<IPlatformBrowser>().IsClosed)
        {
            return 0;
        }

        // Only after CEF shutdown: no Chromium stream can still call into the mixer.
        ServiceLookup.Get<BrowserMixer>().Stop();
        ServiceLookup.Get<IFrameRunner>().Close();
        _frames = null;
        bool releaseFailed = false;
        if (_windowRetained)
        {
            IDesktopWindow window = ServiceLookup.Get<IDesktopWindow>();
            window.Close();
            releaseFailed = window.ReleaseFailed;
            _windowRetained = false;
        }

        return releaseFailed ? 1 : 0;
    }
}
