// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Desktop.Settings;
using SkiaSharp;
using Xilium.CefGlue;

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
    private const int RecordingAudioChannels = 2;

    // The browser audio's marks in the recording's queue, in order with its packets.
    private const int AudioSilentThroughMark = 1;
    private const int AudioStartedMark = 2;
    private const int AudioStoppedMark = 3;

    private static readonly TimeSpan BrowserCloseTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(1);

    // The browser's audio handed to the recording's thread: the mixer's stereo blocks, at most a cycle each, for as long as
    // the frames thread may fall behind (held 539 ms at worst in the screen probes; room for 2 s), made once so a packet
    // never allocates. A packet with no room is dropped, counted and reported as the run's audio failure.
    private readonly AudioBlockQueue _recordingAudio = new(IMixer.SampleRate * 2 * RecordingAudioChannels, 1024);
    private readonly float[] _recordingBlock = new float[IMixer.MaximumCycleFrames * RecordingAudioChannels];
    private readonly Action _drainRecordingAudio;
    private readonly RecordingPipeline _recording = RecordingPipeline.Create();
    private readonly FrameStatistics _statistics = FrameStatistics.Create();
    private readonly CallbackFailures _graphics = new();
    private bool _windowRetained;
    private bool _shutdownPending;
    private bool _browserStarted;
    private DesktopFrames? _frames;
    private SKSizeI _viewport;
    private long _recordingDropsReported;

    /// <summary>
    /// Initializes a new instance of the <see cref="DesktopRun"/> class: the process's one desktop, made only in the
    /// assembly's Register method.
    /// </summary>
    internal DesktopRun() => _drainRecordingAudio = DrainRecordingAudio;

    /// <inheritdoc />
    public string? LastRecordingError => _recording.RecordingError;

    /// <inheritdoc />
    public string? LastAudioError => _recording.AudioError;

    /// <inheritdoc />
    public string LastFrameStatistics => _statistics.Describe(LastAudioError);

    /// <inheritdoc />
    public string FrameTimeline(long from, TimeSpan length) => _statistics.Timeline(from, length, ServiceLookup.Get<TimeProvider>());

    /// <inheritdoc />
    public int Run(IApplicationSession application, IStartupTimeline startup)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(startup);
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
            IDesktopWindow window = OpenWindow();
            DesktopFrames frames = DesktopFrames.Create(window, _recording, _statistics, BootShow.Create(), Composition());
            _frames = frames;
            IFrameRunner frameThread = StartFrames(frames);
            ReportFirstFrame(frames, startup);

            // The browser's audio output plays before CEF loads, so Chromium's first stream is pulled from its first sample.
            // An output that cannot start ends the run with its error. From the mixer's start its packets, placed where they
            // were produced, define the recording's audio (MixerStarted).
            ServiceLookup.Get<BrowserMixer>().Start(ServiceLookup.Get<TimeProvider>());
            frameThread.Invoke(_recording.MixerStarted);

            // Page speech, when the OS serves it, is up before the browser starts.
            ServiceLookup.Get<IPageSpeech>().Start(application, ServiceLookup.Get<TimeProvider>());
            browserStartAttempted = true;
            _browserStarted = true;
            _viewport = frames.Scene;
            ServiceLookup.Get<IPlatformBrowser>().Start(application.StartupPage, _viewport.Width, _viewport.Height);
            RunFrames(window, frames, frameThread, application, startup);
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
            CloseBrowserAndFinishRecording(browserStartAttempted);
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
        ServiceLookup.Get<IPageSpeech>().Shutdown();
        return Release();
    }

    /// <inheritdoc />
    public void OnAcceleratedFrame(Handle frame, CefColorType format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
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
            frames.Import(popup ? BrowserLayer.Popup : BrowserLayer.Page, frame, format, width, height, visible);
        }
        catch (Exception error) when (_graphics.Record(CallbackSites.BrowserFrame, error))
        {
            // A managed exception must not unwind into Chromium; the frame loop rethrows it.
        }
    }

    /// <inheritdoc />
    public void OnPopup(bool visible, int x, int y, int width, int height) => _frames?.Popup(visible, x, y, width, height);

    /// <inheritdoc />
    public void OnAudioStarted(int channels, int sampleRate)
    {
        // The format travels in the queue, ahead of the stream's packets: the channels above the rate's 32 bits.
        _ = _recordingAudio.TryMark(AudioStartedMark, ((long)channels << 32) | (uint)sampleRate);
        OnRecordingThread(_drainRecordingAudio);
    }

    /// <inheritdoc />
    [AllocationFree]
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts)
    {
        // The packet is borrowed for this call: it is copied into the recording's queue, which its thread drains.
        _ = _recordingAudio.TryWrite(planarSamples, frames, pts);
    }

    /// <inheritdoc />
    [AllocationFree]
    public void OnAudioSilentThrough(long pts) => _ = _recordingAudio.TryMark(AudioSilentThroughMark, pts);

    /// <inheritdoc />
    public void OnAudioStopped()
    {
        _ = _recordingAudio.TryMark(AudioStoppedMark, 0);
        OnRecordingThread(_drainRecordingAudio);
    }

    /// <inheritdoc />
    public void OnAudioError(string message) => OnRecordingThread(() =>
    {
        DrainRecordingAudio();
        _recording.AudioFailed(message);
    });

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

    /// <summary>
    /// The fixed composition of a run recorded (setting run.record) at a fixed size (setting recording.size); any other run
    /// follows the window.
    /// </summary>
    private static SKSizeI? Composition() =>
        ServiceLookup.Get<ISettings>().Read(RunSettings.Record) is not null && ServiceLookup.Get<ISettings>().Read(RecordingSettings.Size) is { } size
            ? new SKSizeI(size.Width, size.Height)
            : null;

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

    /// <summary>
    /// The recording's thread: hands the browser's queued audio to the recording in the order it came, the stream's start,
    /// stop and ends of silence among its packets, and reports packets the queue dropped.
    /// </summary>
    private void DrainRecordingAudio()
    {
        while (_recordingAudio.TryRead(_recordingBlock, out int mark, out int channels, out int frames, out long stamp))
        {
            switch (mark)
            {
                case AudioStartedMark:
                    _recording.AudioStarted((int)(stamp >> 32), (int)(uint)stamp);
                    break;
                case AudioStoppedMark:
                    _recording.AudioStopped();
                    break;
                case AudioSilentThroughMark:
                    _frames?.SilenceMarked(stamp);
                    _recording.AudioSilentThrough(stamp);
                    break;
                default:
                    _frames?.AudioArrived(frames);
                    _recording.AudioPacket(_recordingBlock.AsSpan(0, channels * frames), frames, stamp);
                    break;
            }
        }

        long dropped = _recordingAudio.Dropped;
        if (dropped != _recordingDropsReported)
        {
            _recordingDropsReported = dropped;
            _recording.AudioFailed(string.Create(CultureInfo.InvariantCulture, $"{dropped} browser audio packets were dropped because the recording's thread fell behind."));
        }
    }

    /// <summary>Opens the registered window at the scene's size; it stays retained until the browser has closed.</summary>
    private IDesktopWindow OpenWindow()
    {
        IDesktopWindow window = ServiceLookup.Get<IDesktopWindow>();
        window.Open(SceneDrawing.Width, SceneDrawing.Height, _graphics);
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
    private IFrameRunner StartFrames(DesktopFrames frames)
    {
        IFrameRunner frameThread = ServiceLookup.Get<IFrameRunner>();
        frameThread.Open(frames);
        frameThread.Every(_drainRecordingAudio);
        if (ServiceLookup.Get<ISettings>().Read(RunSettings.Record) is not { } recordingPath)
        {
            frameThread.StartFrames(null);
            return frameThread;
        }

        SKSizeI size = EncoderSize.Even(frames.Composition);
        _statistics.RecordingSize = size;
        frameThread.StartFrames(() =>
        {
            IVideoEncoder encoder = ServiceLookup.Get<IVideoEncoder>();
            encoder.Start(recordingPath, size, FrameClock.DefaultFramesPerSecond);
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

    private void RunFrames(IDesktopWindow window, DesktopFrames frames, IFrameRunner frameThread, IApplicationSession application, IStartupTimeline startup)
    {
        var follower = new ApplicationPageFollower();
        bool firstFrameReported = ReportFirstFrame(frames, startup);
        bool showFinishedReported = false;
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
                if (ServiceLookup.Get<IRunControl>().EndRequested || (follower.FirstApplicationReady is { } ready && ServiceLookup.Get<ISettings>().Read(RunSettings.Duration) is { } duration && ServiceLookup.Get<TimeProvider>().GetElapsedTime(ready) >= duration))
                {
                    break;
                }

                // One frame clock: each tick the frames thread rendered asks the browser for its next frame. The pump of a
                // later iteration delivers that frame and the orb slot its page reported in it, both shown on a later tick.
                if (frameThread.TakeRendered())
                {
                    ServiceLookup.Get<IPlatformBrowser>().BeginFrame();
                    frames.BrowserFrameAsked();
                }
            }

            Task.Delay(PumpInterval, ServiceLookup.Get<TimeProvider>()).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Gives the frames the window's size, read here on the main thread; keeps the page's viewport at the frames' scene (one
    /// CSS pixel is one point), resizing the browser when the scene follows a change of the window's size; draws the orb where
    /// the page last reported its slot; and plays the orb in the motion the OS's Reduce Motion setting asks for.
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
        frames.FollowMotion(ServiceLookup.Get<MotionPreference>().Reduced());
    }

    /// <summary>
    /// Closes a browser whose start was attempted and waits until it has closed, then finalizes the recording, all before CEF
    /// shuts down (<see cref="Shutdown"/>): the finished MP4 and the run's results must not depend on CEF surviving its own
    /// shutdown, whose ten-second teardown watchdog ends the process (exit 2) when a busy Mac slows its profile writes. Closing
    /// the page stops its audio: Chromium's audio reaches the recording only through this thread's browser pump, which does
    /// not run between the close and the finish, and the finished recording takes no packet the pump or CEF's shutdown hands
    /// over after it. A browser that did not close cannot deliver one either, and the recording is still finalized.
    /// </summary>
    private void CloseBrowserAndFinishRecording(bool browserStartAttempted)
    {
        try
        {
            if (browserStartAttempted)
            {
                CloseBrowser();
            }
        }
        finally
        {
            FinishRecording();
        }
    }

    /// <summary>Requests the browser's close and pumps until it closes; fails after ten seconds.</summary>
    /// <exception cref="IOException">Chromium did not close in time.</exception>
    private void CloseBrowser()
    {
        if (ServiceLookup.Get<IPlatformBrowser>().IsClosed)
        {
            return;
        }

        ServiceLookup.Get<IPlatformBrowser>().RequestClose();
        long closing = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        while (!ServiceLookup.Get<IPlatformBrowser>().IsClosed && ServiceLookup.Get<TimeProvider>().GetElapsedTime(closing) < BrowserCloseTimeout)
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

            Task.Delay(PumpInterval, ServiceLookup.Get<TimeProvider>()).GetAwaiter().GetResult();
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
