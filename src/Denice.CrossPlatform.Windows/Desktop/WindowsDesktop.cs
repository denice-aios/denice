// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Desktop;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Recording;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// Owns the Win32 window, hardware compositor, optional hardware encoder, browser mixer and shared CEF lifetime. The mixer
/// plays before the browser starts and is released after CEF shutdown; its drained audio goes to the shared
/// <see cref="RecordingPipeline"/>, and each presented composition is the recording's video frame on the run's 60 Hz
/// <see cref="FrameClock"/>, whose origin the audio track shares.
/// </summary>
internal sealed class WindowsDesktop : IPlatformDesktop, IPlatformBrowserFrameSink, IPlatformBrowserAudioSink, IDisposable
{
    private readonly Lock _graphics = new();
    private readonly IPlatformBrowser _browser;
    private readonly BrowserMixer _audio;
    private readonly BrowserGpuCopyTermination _termination;
    private readonly RecordingPipeline _recording = RecordingPipeline.Create();
    private readonly ICallbackFailures _graphicsFailures = CallbackFailures.Create();
    private WindowsWindow? _window;
    private WindowsGpuContext? _context;
    private WindowsSharedFrame? _view;
    private WindowsSharedFrame? _popup;
    private OrbScene? _scene;
    private FrameClock? _frames;
    private SKSizeI _recordingSize;
    private SKRect _viewSource;
    private SKRect _popupSource;
    private SKRect _popupDestination;
    private bool _hasView;
    private bool _hasPopup;
    private bool _popupVisible;
    private long _renderedFrames;
    private bool _cleanupFailed;

    private WindowsDesktop(IPlatformBrowser browser, BrowserMixer audio, BrowserGpuCopyTermination termination)
    {
        _browser = browser;
        _audio = audio;
        _termination = termination;
    }

    /// <inheritdoc />
    public string? LastRecordingError => _recording.RecordingError;

    /// <inheritdoc />
    public string? LastAudioError => _recording.AudioError;

    /// <inheritdoc />
    public string LastFrameStatistics => string.Create(CultureInfo.InvariantCulture, $"Rendered {_renderedFrames} hardware GPU frames; recorded {_recording.EncodedFrames} video frames including holds at {_recordingSize.Width}x{_recordingSize.Height}.");

    /// <inheritdoc />
    public int Run(IApplicationSession application, string? recordingPath, double? durationSeconds, TimeProvider clock, string browserCachePath, int browserDebugPort, TimeSpan browserGpuCopyTimeout)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(clock);
        _recording.Reset();
        _graphicsFailures.Reset();
        _renderedFrames = 0;
        _recordingSize = default;
        _hasView = false;
        _hasPopup = false;
        _popupVisible = false;
        if (_context is not null || _window is not null)
        {
            throw new InvalidOperationException("A prior Windows desktop lifetime has not finished shutdown.");
        }

        bool startAttempted = false;
        try
        {
            _window = WindowsWindow.Create(OrbScene.Width, OrbScene.Height, _graphicsFailures);
            _context = WindowsGpuContext.Create();
            _context.AttachWindow(_window.Handle);
            _view = new WindowsSharedFrame(_context.Device, browserGpuCopyTimeout, _termination, clock);
            _popup = new WindowsSharedFrame(_context.Device, browserGpuCopyTimeout, _termination, clock);
            _scene = _context.CreateScene();
            StartRecording(recordingPath, clock);
            _window.AttachBrowser(_browser);
            RenderNext(_scene);

            // The browser's audio output plays before CEF loads, so Chromium's first stream is pulled from its first sample.
            // An output that cannot start ends the run with its error.
            _audio.Start(clock);
            _recording.MixerStarted();
            startAttempted = true;
            _browser.Start(application.StartupPage, OrbScene.Width, OrbScene.Height, this, this, browserCachePath, browserDebugPort);
            RunFrames(_window, _scene, new ApplicationPageFollower(application, _browser, clock), durationSeconds, clock);

            // The run's frames have ended: the recording takes no more audio, and one with no video frame failed to start.
            _recording.StopIntake();
        }
        finally
        {
            // Stop the session before the browser closes, so no retry navigates after close.
            application.RequestStop();
            CloseBrowserAndFinishRecording(startAttempted, clock);

            // The mixer is released only after CEF shutdown, when no Chromium stream can call into it any more.
            if (_browser.IsClosed)
            {
                _audio.Dispose();
            }

            Dispose();
        }

        return _cleanupFailed ? 1 : 0;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!_browser.IsClosed)
        {
            // Native CEF callbacks retain this owner and its graphics until closure.
            return;
        }

        _scene?.Dispose();
        _view?.Dispose();
        _popup?.Dispose();
        _context?.Dispose();
        _window?.Dispose();
        _cleanupFailed |= _context?.CleanupFailed == true || _window?.CleanupFailed == true;
        _frames = null;
        _scene = null;
        _view = null;
        _popup = null;
        _context = null;
        _window = null;
    }

    /// <inheritdoc />
    public void OnAcceleratedFrame(scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
    {
        // Checked conditions are recorded without being thrown; the frame loop rethrows the first failure.
        if ((CefColorType)format is not (CefColorType.Bgra8888 or CefColorType.Rgba8888))
        {
            _ = _graphicsFailures.Record(CallbackSites.BrowserFrame, new BrowserFrameException("CEF supplied an unsupported Windows GPU color format."));
            return;
        }

        int cropWidth = visibleWidth > 0 ? visibleWidth : width;
        int cropHeight = visibleHeight > 0 ? visibleHeight : height;
        if (visibleX < 0 || visibleY < 0 || cropWidth <= 0 || cropHeight <= 0
            || (long)visibleX + cropWidth > width || (long)visibleY + cropHeight > height)
        {
            _ = _graphicsFailures.Record(CallbackSites.BrowserFrame, new BrowserFrameException("CEF supplied a visible rectangle outside its GPU texture."));
            return;
        }

        lock (_graphics)
        {
            if ((popup ? _popup : _view) is not { } target)
            {
                _ = _graphicsFailures.Record(CallbackSites.BrowserFrame, new BrowserFrameException("The desktop GPU importer is unavailable."));
                return;
            }

            try
            {
                target.Copy(in buffer, width, height);
            }
            catch (Exception error) when (_graphicsFailures.Record(CallbackSites.BrowserFrame, error))
            {
                // A managed exception must not unwind into Chromium; the frame loop rethrows it.
                return;
            }

            var source = SKRect.Create(visibleX, visibleY, cropWidth, cropHeight);
            if (popup)
            {
                _popupSource = source;
                _hasPopup = true;
            }
            else
            {
                _viewSource = source;
                _hasView = true;
            }
        }
    }

    /// <inheritdoc />
    public void OnPopup(bool visible, int x, int y, int width, int height)
    {
        lock (_graphics)
        {
            _popupVisible = visible;
            _popupDestination = SKRect.Create(x, y, width, height);
        }
    }

    /// <inheritdoc />
    public void OnAudioStarted(int channels, int sampleRate) => _recording.AudioStarted(channels, sampleRate);

    /// <inheritdoc />
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts) => _recording.AudioPacket(planarSamples, frames, pts);

    /// <inheritdoc />
    public void OnAudioStopped() => _recording.AudioStopped();

    /// <inheritdoc />
    public void OnAudioError(string message) => _recording.AudioFailed(message);

    /// <summary>Creates the platform desktop with the shared browser lifecycle.</summary>
    /// <param name="termination">Ends the process when a borrowed browser GPU frame cannot be completed safely.</param>
    /// <returns>The native desktop capability.</returns>
    internal static IPlatformDesktop Create(BrowserGpuCopyTermination termination)
    {
        var audio = WindowsBrowserAudio.Create();
        return new WindowsDesktop(CrossPlatform.Browser.CefPlatformBrowser.Create(audio), audio, termination);
    }

    private void RunFrames(WindowsWindow window, OrbScene scene, ApplicationPageFollower follower, double? durationSeconds, TimeProvider clock)
    {
        while (window.IsOpen && !_browser.IsClosed)
        {
            window.Pump();
            _browser.Pump();
            _graphicsFailures.ThrowIfFailed();
            if (!window.IsOpen)
            {
                break;
            }

            bool hasView;
            lock (_graphics)
            {
                hasView = _hasView;
            }

            follower.Tick(hasView);
            if (follower.FirstApplicationReady is { } ready && durationSeconds.HasValue && clock.GetElapsedTime(ready).TotalSeconds >= durationSeconds.Value)
            {
                break;
            }

            RenderNext(scene);
            Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Creates the optional encoder on the compositor's device at the window's client pixel size, aligned up to even, and
    /// attaches it to the pipeline before the browser starts; the run's frame timeline starts with it. The presented
    /// composition has the client size, so it is recorded 1:1; the encoder's converter aspect-fits a frame of another size,
    /// after a resize or an odd dimension.
    /// </summary>
    /// <remarks>An encoder that cannot start, its AAC track included, ends the run with its error.</remarks>
    private void StartRecording(string? recordingPath, TimeProvider clock)
    {
        if (recordingPath is not null)
        {
            _recordingSize = EncoderSize.Even(_window!.GetClientSize());
        }

        _frames = _recording.Start(clock, recordingPath is null ? null : () => WindowsVideoEncoder.Create(recordingPath, _context!.Device, (uint)_recordingSize.Width, (uint)_recordingSize.Height, clock, Presentation), ShowTitle);
    }

    private IGpuTexture Presentation() => _context!.Presentation;

    private void ShowTitle(string title) => _window!.ShowTitle(title);

    /// <summary>Renders the current 60 Hz slot unless it was already rendered.</summary>
    private void RenderNext(OrbScene scene)
    {
        if (_frames!.TryNextFrame(out long frameIndex, out double seconds))
        {
            Render(scene, seconds, frameIndex);
        }
    }

    /// <summary>
    /// Closes and shuts down a started browser, then finalizes the recording. After CEF shutdown no browser audio packet can
    /// arrive; Chromium's audio reaches the recorder only through this thread's browser pump, so a browser that did not
    /// close cannot deliver one either, and the recording is still finalized.
    /// </summary>
    private void CloseBrowserAndFinishRecording(bool startAttempted, TimeProvider clock)
    {
        try
        {
            if (startAttempted)
            {
                CloseBrowser(clock);
                _browser.Shutdown();
            }
        }
        finally
        {
            FinishRecording();
        }
    }

    /// <summary>Finalizes the recording; a failure after the recording started is the run's recording error.</summary>
    private void FinishRecording() => _recording.Finish();

    private void Render(OrbScene scene, double seconds, long frameIndex)
    {
        lock (_graphics)
        {
            SKSizeI size = _window!.GetClientSize();
            if (size.Width <= 0 || size.Height <= 0)
            {
                return;
            }

            WindowsGpuContext context = _context!;
            context.MakeCurrent();
            using SKSurface target = context.CreatePresentationTarget(size.Width, size.Height);
            SKCanvas canvas = target.Canvas;
            canvas.Clear(SKColors.Black);
            float scale = Math.Min(size.Width / (float)OrbScene.Width, size.Height / (float)OrbScene.Height);
            canvas.Translate((size.Width - (OrbScene.Width * scale)) / 2, (size.Height - (OrbScene.Height * scale)) / 2);
            canvas.Scale(scale);
            scene.Draw(canvas, seconds);
            if (_hasView)
            {
                context.DrawTexture(_view!.Texture, canvas, _viewSource, SKRect.Create(OrbScene.Width, OrbScene.Height));
            }

            if (_popupVisible && _hasPopup)
            {
                context.DrawTexture(_popup!.Texture, canvas, _popupSource, _popupDestination);
            }

            target.Flush();
            context.FlushAndWait();
            context.MakeCurrent();
            context.ResetSkia();
            using SKSurface screen = context.CreateWindowTarget(size.Width, size.Height);
            context.DrawTexture(context.Presentation, screen.Canvas, SKRect.Create(size.Width, size.Height), SKRect.Create(size.Width, size.Height));
            screen.Flush();
            _recording.RecordFrame(frameIndex);
            context.Present();
            _renderedFrames++;
        }
    }

    private void CloseBrowser(TimeProvider clock)
    {
        if (_browser.IsClosed)
        {
            return;
        }

        _browser.RequestClose();
        long started = clock.GetTimestamp();
        while (!_browser.IsClosed && clock.GetElapsedTime(started).TotalSeconds < 10)
        {
            _window!.Pump();
            _browser.Pump();
            Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
        }

        if (!_browser.IsClosed)
        {
            throw new IOException("Chromium did not close within ten seconds.");
        }
    }
}
