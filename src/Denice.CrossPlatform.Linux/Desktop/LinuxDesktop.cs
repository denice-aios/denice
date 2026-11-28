// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Desktop;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>Coordinates X11, EGL composition, the browser audio mixer and the stock CEF browser lifetime.</summary>
internal sealed class LinuxDesktop : IPlatformDesktop, IPlatformBrowserFrameSink, IPlatformBrowserAudioSink, IDisposable
{
    /// <summary>The recording refusal: the GPU video recorder is not yet connected to this desktop's compositor.</summary>
    internal const string UnconnectedRecording = "Linux MP4 recording is not yet connected to the compositor.";

    private readonly Lock _recordingLock = new();
    private readonly IPlatformBrowser _browser;
    private readonly LinuxBrowserAudioMixer _audio;
    private readonly RecorderAudioForwarder _recorderAudio;
    private LinuxGpuContext? _graphics;
    private LinuxSharedFrame? _main;
    private LinuxSharedFrame? _popup;
    private OrbScene? _scene;
    private SKRect _mainVisible;
    private SKRect _popupVisible;
    private SKRect _popupDestination;
    private bool _popupShown;
    private bool _hasMain;
    private bool _hasPopup;
    private Exception? _callbackError;
    private long _frames;
    private long _imports;
    private long _lastFrame = -1;
    private string _renderer = string.Empty;

    private LinuxDesktop(IPlatformBrowser browser, LinuxBrowserAudioMixer audio)
    {
        _browser = browser;
        _audio = audio;
        _recorderAudio = RecorderAudioForwarder.Create(_recordingLock);
    }

    /// <inheritdoc />
    public string? LastRecordingError => _recorderAudio.RecordingError;

    /// <inheritdoc />
    public string? LastAudioError => _recorderAudio.AudioError;

    /// <inheritdoc />
    public string LastFrameStatistics => string.Create(CultureInfo.InvariantCulture, $"Renderer: {_renderer}. Presented {_frames} frames; copied {_imports} CEF DMA-BUF frames. Recording is unavailable. Browser audio: {(LastAudioError is { } audioError ? "FAILED: " + audioError : "no failures.")}");

    /// <inheritdoc />
    public int Run(IApplicationSession application, string? recordingPath, double? durationSeconds, TimeProvider clock, string browserCachePath, int browserDebugPort, TimeSpan browserGpuCopyTimeout)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(clock);
        _recorderAudio.Reset();
        if (recordingPath is not null)
        {
            lock (_recordingLock)
            {
                _recorderAudio.RecordingError = UnconnectedRecording;
            }

            return 1;
        }

        if (_graphics is not null)
        {
            throw new InvalidOperationException("A prior Linux desktop lifetime has not finished shutdown.");
        }

        ResetRun();
        bool startAttempted = false;
        try
        {
            // X11 startup trapping is finished and restored before CefInitialize.
            _graphics = LinuxGpuContext.Create(OrbScene.Width, OrbScene.Height);
            _renderer = _graphics.Renderer;
            _main = new LinuxSharedFrame(_graphics);
            _popup = new LinuxSharedFrame(_graphics);
            _scene = OrbScene.Create(_graphics.Skia);
            _graphics.Window.AttachBrowser(_browser);

            // The browser's audio output plays before CEF loads, so Chromium's first stream is pulled from its first sample,
            // and an output that cannot start fails the run here.
            _audio.Start(clock);
            startAttempted = true;
            _browser.Start(application.StartupPage, OrbScene.Width, OrbScene.Height, this, this, browserCachePath, browserDebugPort);
            RunFrames(new ApplicationPageFollower(application, _browser, clock), durationSeconds, clock);
        }
        finally
        {
            // Stop the session before the browser closes, so no retry navigates after close.
            application.RequestStop();
            if (startAttempted)
            {
                CloseBrowser(clock);
                _browser.Shutdown();
            }

            // Only after CEF shutdown: no Chromium stream can still call into the mixer. A browser that did not close
            // leaves CloseBrowser's failure propagating above, with the mixer, like the graphics, still retained.
            _audio.Dispose();
            Dispose();
        }

        return 0;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!_browser.IsClosed)
        {
            // CloseBrowser reports the shutdown failure. Retain resources while
            // native callbacks can still reference them rather than freeing early.
            return;
        }

        _scene?.Dispose();
        _main?.Dispose();
        _popup?.Dispose();
        _graphics?.Dispose();
        _scene = null;
        _main = null;
        _popup = null;
        _graphics = null;
    }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1031", Justification = "The managed application loop rethrows errors captured at the unmanaged browser callback boundary.")]
    public void OnAcceleratedFrame(scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
    {
        try
        {
            if (visibleX < 0 || visibleY < 0 || visibleWidth <= 0 || visibleHeight <= 0
                || (long)visibleX + visibleWidth > width || (long)visibleY + visibleHeight > height)
            {
                throw new ArgumentException("CEF supplied a visible rectangle outside its coded GPU frame.", nameof(visibleWidth));
            }

            LinuxSharedFrame importer = (popup ? _popup : _main) ?? throw new InvalidOperationException("The Linux GPU importer is unavailable.");
            importer.Copy(in buffer, format, width, height);
            var visible = new SKRect(visibleX, visibleY, visibleX + visibleWidth, visibleY + visibleHeight);
            if (popup)
            {
                _popupVisible = visible;
                _hasPopup = true;
            }
            else
            {
                _mainVisible = visible;
                _hasMain = true;
            }

            _imports++;
        }
        catch (Exception error)
        {
            _callbackError = error;
        }
    }

    /// <inheritdoc />
    public void OnPopup(bool visible, int x, int y, int width, int height)
    {
        _popupShown = visible;
        _popupDestination = new SKRect(x, y, x + width, y + height);
    }

    /// <inheritdoc />
    public void OnAudioStarted(int channels, int sampleRate) => _recorderAudio.Started(channels, sampleRate);

    /// <inheritdoc />
    public void OnAudioPacket(nint planarFloatPointers, int frames, long pts) => _recorderAudio.Packet(planarFloatPointers, frames, pts);

    /// <inheritdoc />
    public void OnAudioStopped() => _recorderAudio.Stopped();

    /// <inheritdoc />
    public void OnAudioError(string message) => _recorderAudio.Failed(message);

    /// <summary>Creates the Linux desktop service.</summary>
    /// <returns>The desktop with its browser and audio mixer collaborators.</returns>
    internal static IPlatformDesktop Create()
    {
        var audio = LinuxBrowserAudioMixer.Create();
        return new LinuxDesktop(CefPlatformBrowser.Create(audio), audio);
    }

    private void ResetRun()
    {
        _callbackError = null;
        _frames = 0;
        _imports = 0;
        _lastFrame = -1;
        _hasMain = false;
        _hasPopup = false;
        _popupShown = false;
    }

    private void RunFrames(ApplicationPageFollower follower, double? durationSeconds, TimeProvider clock)
    {
        LinuxGpuContext graphics = _graphics!;
        long origin = clock.GetTimestamp();
        while (!graphics.Window.CloseRequested && !_browser.IsClosed)
        {
            graphics.Window.Pump();
            _browser.Pump();
            ThrowCallbackError();
            follower.Tick(_hasMain);
            if (follower.FirstApplicationReady is { } ready && durationSeconds.HasValue && clock.GetElapsedTime(ready).TotalSeconds >= durationSeconds.Value)
            {
                break;
            }

            Render(clock.GetElapsedTime(origin).TotalSeconds);
            Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
        }
    }

    private void Render(double seconds)
    {
        long index = (long)(seconds * 60);
        LinuxGpuContext graphics = _graphics!;
        SKSizeI size = graphics.Window.Size;
        if (index <= _lastFrame || size.Width <= 0 || size.Height <= 0 || graphics.Window.CloseRequested)
        {
            return;
        }

        using SKSurface target = graphics.CreateWindowTarget();
        SKCanvas canvas = target.Canvas;
        canvas.Clear(SKColors.Black);
        float scale = Math.Min(size.Width / (float)OrbScene.Width, size.Height / (float)OrbScene.Height);
        canvas.Translate((size.Width - (OrbScene.Width * scale)) / 2, (size.Height - (OrbScene.Height * scale)) / 2);
        canvas.Scale(scale);
        _scene!.Draw(canvas, seconds);
        if (_hasMain)
        {
            using SKImage image = _main!.Surface.Snapshot();
            canvas.DrawImage(image, _mainVisible, new SKRect(0, 0, OrbScene.Width, OrbScene.Height), new SKSamplingOptions(SKFilterMode.Linear));
        }

        if (_popupShown && _hasPopup)
        {
            using SKImage image = _popup!.Surface.Snapshot();
            canvas.DrawImage(image, _popupVisible, _popupDestination, new SKSamplingOptions(SKFilterMode.Linear));
        }

        target.Flush();
        graphics.Present();
        _lastFrame = index;
        _frames++;
    }

    private void CloseBrowser(TimeProvider clock)
    {
        _browser.RequestClose();
        long origin = clock.GetTimestamp();
        while (!_browser.IsClosed && clock.GetElapsedTime(origin).TotalSeconds < 10)
        {
            _browser.Pump();
            Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
        }

        if (!_browser.IsClosed)
        {
            throw new IOException("CEF did not complete Linux browser shutdown within ten seconds; graphics resources remain borrowed.");
        }
    }

    private void ThrowCallbackError()
    {
        if (_callbackError is { } error)
        {
            _callbackError = null;
            throw new InvalidOperationException("Linux browser GPU processing failed.", error);
        }
    }
}
