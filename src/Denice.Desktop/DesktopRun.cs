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
/// speech, browser; the loop (iteration scope, OS events, browser pump, graphics failures rethrown, the page follower, the
/// duration, the 60 Hz render through <see cref="DesktopFrames"/>, a 1 ms delay); stop order session stop, recording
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

    private DesktopRun(IDesktopHost host) => _host = host;

    /// <inheritdoc />
    public string? LastRecordingError => _recording.RecordingError;

    /// <inheritdoc />
    public string? LastAudioError => _recording.AudioError;

    /// <inheritdoc />
    public string LastFrameStatistics => _statistics.Describe(LastAudioError);

    private IPlatformBrowser Browser => _host.Browser;

    /// <inheritdoc />
    public int Run(IApplicationSession application, string? recordingPath, double? durationSeconds, TimeProvider clock, string browserCachePath, int browserDebugPort, TimeSpan browserGpuCopyTimeout)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(clock);
        if (_window is not null)
        {
            throw new InvalidOperationException("A prior desktop run has not finished shutdown: its browser did not close.");
        }

        _recording.Reset();
        _graphics.Reset();
        _statistics.Reset();
        bool browserStartAttempted = false;
        int exitCode;
        try
        {
            IDesktopWindow window = _host.OpenWindow(OrbScene.Width, OrbScene.Height, _graphics, browserGpuCopyTimeout, clock);
            _window = window;
            _statistics.Renderer = window.Renderer;
            _frames = DesktopFrames.Create(window, _recording, _statistics, clock);
            StartFrames(window, _frames, recordingPath, clock);

            // The browser's audio output plays before CEF loads, so Chromium's first stream is pulled from its first sample.
            // An output that cannot start ends the run with its error. From the mixer's start its packets, placed where they
            // were produced, define the recording's audio (MixerStarted).
            _host.StartAudio(clock);
            _recording.MixerStarted();

            // Page speech, when the OS serves it, is up before the browser starts.
            _host.Speech.Start(application, clock);
            browserStartAttempted = true;
            Spike.SpikeTabs? spike = Spike.SpikeTabs.Current;
            if (spike is not null)
            {
                // SPIKE: the main page is the spike's page (its controls host the embedded views); no application follower.
                spike.Frames = _frames;
                Browser.Start(spike.MainUrl, OrbScene.Width, OrbScene.Height, this, this, browserCachePath, browserDebugPort);
                RunFrames(window, _frames, null, durationSeconds, clock);
            }
            else
            {
                Browser.Start(application.StartupPage, OrbScene.Width, OrbScene.Height, this, this, browserCachePath, browserDebugPort);
                RunFrames(window, _frames, new ApplicationPageFollower(application, Browser, clock), durationSeconds, clock);
            }

            // Stop the session before the browser closes, so no retry navigates after close. The run's frames have ended:
            // the recording takes no more audio, and one with no video frame failed to start.
            application.RequestStop();
            _recording.StopIntake();
        }
        finally
        {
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

    private void RunFrames(IDesktopWindow window, DesktopFrames frames, ApplicationPageFollower? follower, double? durationSeconds, TimeProvider clock)
    {
        Spike.SpikeTabs? spike = Spike.SpikeTabs.Current;
        IPlatformBrowser input = spike?.Route(Browser) ?? Browser;
        while (window.IsOpen && !Browser.IsClosed && !(spike?.Finished ?? false))
        {
            using (window.BeginIteration())
            {
                window.PumpEvents(input);
                Browser.Pump();
                _graphics.ThrowIfFailed();
                if (!window.IsOpen)
                {
                    break;
                }

                follower?.Tick(frames.HasPage);
                spike?.Tick();
                if (follower?.FirstApplicationReady is { } ready && durationSeconds.HasValue && clock.GetElapsedTime(ready).TotalSeconds >= durationSeconds.Value)
                {
                    break;
                }

                frames.Render();
            }

            Task.Delay(PumpInterval, clock).GetAwaiter().GetResult();
        }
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
        Spike.SpikeTabs? spike = Spike.SpikeTabs.Current;
        spike?.CloseAll();
        if (Browser.IsClosed && !(spike?.HasOpenTabs ?? false))
        {
            spike?.ReleaseContext();
            return;
        }

        Browser.RequestClose();
        long closing = clock.GetTimestamp();
        while ((!Browser.IsClosed || (spike?.HasOpenTabs ?? false)) && clock.GetElapsedTime(closing) < BrowserCloseTimeout)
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

        spike?.Log("all browsers closed; CEF shutting down");
        spike?.ReleaseContext();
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
