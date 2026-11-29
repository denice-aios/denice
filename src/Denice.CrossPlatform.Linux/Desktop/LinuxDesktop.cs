// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Desktop;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Recording;
using Denice.CrossPlatform.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// Coordinates X11, EGL composition, the optional hardware recorder, the browser audio mixer and the stock CEF browser
/// lifetime. While recording, each frame is composed into a fixed-size owned texture that is presented in the window and
/// submitted to the recorder with its 60 Hz slot time from the recorder's origin, the origin the audio track also uses.
/// </summary>
internal sealed class LinuxDesktop : IPlatformDesktop, IPlatformBrowserFrameSink, IPlatformBrowserAudioSink, IDisposable
{
    private const int FramesPerSecond = 60;
    private const ulong NanosecondsPerSecond = 1_000_000_000;
    private readonly Lock _recordingLock = new();
    private readonly IPlatformBrowser _browser;
    private readonly BrowserMixer _audio;
    private readonly string _baseDirectory;
    private readonly RecorderAudioForwarder _recorderAudio;
    private LinuxGpuContext? _graphics;
    private LinuxSharedFrame? _main;
    private LinuxSharedFrame? _popup;
    private OrbScene? _scene;
    private LinuxOwnedTexture? _composition;
    private LinuxVideoRecorder? _recorder;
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
    private ulong _recordedFrames;
    private long _skippedRecordingFrames;
    private string _renderer = string.Empty;

    private LinuxDesktop(IPlatformBrowser browser, BrowserMixer audio, string baseDirectory)
    {
        _browser = browser;
        _audio = audio;
        _baseDirectory = baseDirectory;
        _recorderAudio = RecorderAudioForwarder.Create(_recordingLock);
    }

    /// <inheritdoc />
    public string? LastRecordingError => _recorderAudio.RecordingError;

    /// <inheritdoc />
    public string? LastAudioError => _recorderAudio.AudioError;

    /// <inheritdoc />
    public string LastFrameStatistics => string.Create(CultureInfo.InvariantCulture, $"Renderer: {_renderer}. Presented {_frames} frames; copied {_imports} CEF DMA-BUF frames. Recorded {_recordedFrames} video frames; skipped {_skippedRecordingFrames} while the encoder was busy. Browser audio: {(LastAudioError is { } audioError ? "FAILED: " + audioError : "no failures.")}");

    /// <inheritdoc />
    public int Run(IApplicationSession application, string? recordingPath, double? durationSeconds, TimeProvider clock, string browserCachePath, int browserDebugPort, TimeSpan browserGpuCopyTimeout)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(clock);
        _recorderAudio.Reset();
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
            StartRecording(recordingPath, clock);
            _graphics.Window.AttachBrowser(_browser);

            // Video frame times and audio sample positions share the recorder's origin, so frame 0 is its first sample.
            long origin = _recorder?.OriginTimestamp ?? clock.GetTimestamp();
            Render(0);

            // The browser's audio output plays before CEF loads, so Chromium's first stream is pulled from its first sample,
            // and an output that cannot start fails the run here.
            _audio.Start(clock);
            startAttempted = true;
            _browser.Start(application.StartupPage, OrbScene.Width, OrbScene.Height, this, this, browserCachePath, browserDebugPort);
            RunFrames(new ApplicationPageFollower(application, _browser, clock), origin, durationSeconds, clock);

            // The run's frames have ended: the recording takes no more audio, and one with no video frame failed to start.
            _recorderAudio.StopRecording(checked((long)(_recorder?.SubmittedFrames ?? 0)));
        }
        finally
        {
            // Stop the session before the browser closes, so no retry navigates after close.
            application.RequestStop();
            CloseBrowserAndFinishRecording(startAttempted, clock);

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

        _recorder?.Dispose();
        _composition?.Dispose();
        _scene?.Dispose();
        _main?.Dispose();
        _popup?.Dispose();
        _graphics?.Dispose();
        _recorder = null;
        _composition = null;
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
    /// <param name="baseDirectory">The application's base directory, which holds the packaged media runtime the recorder loads.</param>
    /// <returns>The desktop with its browser and audio mixer collaborators.</returns>
    internal static IPlatformDesktop Create(string baseDirectory) => Create(baseDirectory, LinuxBrowserAudioMixer.Create());

    /// <summary>Creates the Linux desktop on a given browser mixer, whose output the mixer starts with each run.</summary>
    /// <param name="baseDirectory">The application's base directory, which holds the packaged media runtime the recorder loads.</param>
    /// <param name="audio">The stopped browser mixer.</param>
    /// <returns>The desktop with its browser and audio mixer collaborators.</returns>
    internal static IPlatformDesktop Create(string baseDirectory, BrowserMixer audio)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);
        ArgumentNullException.ThrowIfNull(audio);
        return new LinuxDesktop(CefPlatformBrowser.Create(audio), audio, baseDirectory);
    }

    private static bool IsRecorderFailure(Exception exception) => exception is IOException or InvalidOperationException or TimeoutException;

    private static ulong FrameTime(long frameIndex) => checked((ulong)frameIndex * NanosecondsPerSecond / FramesPerSecond);

    /// <summary>Clears the window and maps the scene's fixed coordinates into it, centered and aspect-fitted.</summary>
    private static void FitScene(SKCanvas canvas, SKSizeI size)
    {
        canvas.Clear(SKColors.Black);
        float scale = Math.Min(size.Width / (float)OrbScene.Width, size.Height / (float)OrbScene.Height);
        canvas.Translate((size.Width - (OrbScene.Width * scale)) / 2, (size.Height - (OrbScene.Height * scale)) / 2);
        canvas.Scale(scale);
    }

    private void ResetRun()
    {
        _callbackError = null;
        _frames = 0;
        _imports = 0;
        _lastFrame = -1;
        _recordedFrames = 0;
        _skippedRecordingFrames = 0;
        _hasMain = false;
        _hasPopup = false;
        _popupShown = false;
    }

    /// <summary>Creates the optional recorder and its fixed-size composition texture, and attaches it before the browser starts.</summary>
    /// <remarks>A recorder that cannot start, its audio track included, ends the run with its error.</remarks>
    private void StartRecording(string? recordingPath, TimeProvider clock)
    {
        if (recordingPath is null)
        {
            return;
        }

        LinuxGpuContext graphics = _graphics!;
        _composition = LinuxOwnedTexture.Create(graphics, OrbScene.Width, OrbScene.Height);
        _recorder = LinuxVideoRecorder.Create(graphics, _baseDirectory, recordingPath, OrbScene.Width, OrbScene.Height, clock);
        _recorderAudio.Attach(_recorder);
    }

    /// <summary>
    /// Submits the composed frame at its 60 Hz slot time. A frame the busy encoder cannot take yet is skipped, never
    /// renumbered: the next frame keeps its own later time.
    /// </summary>
    private void RecordFrame(LinuxOwnedTexture composition, long frameIndex)
    {
        if (_recorder is not { } recorder)
        {
            return;
        }

        ulong timestamp = FrameTime(frameIndex);
        ulong duration = FrameTime(frameIndex + 1) - timestamp;
        _recorderAudio.RecordVideo(
            () =>
            {
                if (!recorder.TryAppend(composition, timestamp, duration))
                {
                    _skippedRecordingFrames++;
                }
            },
            () => recorder.SubmittedFrames > 0,
            IsRecorderFailure);

        // The recorder's CUDA interop works on the GLES texture outside Skia, so Skia must not trust its cached GL state.
        _graphics!.Skia.ResetContext();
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
    private void FinishRecording()
    {
        if (_recorder is { } recorder)
        {
            _recorderAudio.FinishRecording(recorder.Finish, IsRecorderFailure);
            _recordedFrames = recorder.SubmittedFrames;
        }
    }

    private void RunFrames(ApplicationPageFollower follower, long origin, double? durationSeconds, TimeProvider clock)
    {
        LinuxGpuContext graphics = _graphics!;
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
        FitScene(canvas, size);
        if (_composition is { } composition)
        {
            // Recording: the scene is composed once at the recording size, then shown fitted in the window.
            Compose(composition.Surface.Canvas, seconds);
            composition.Surface.Flush();
            using SKImage image = composition.Surface.Snapshot();
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
            target.Flush();
            RecordFrame(composition, index);
        }
        else
        {
            Compose(canvas, seconds);
            target.Flush();
        }

        graphics.Present();
        _lastFrame = index;
        _frames++;
    }

    /// <summary>Draws the scene, the browser view and a shown popup in the scene's fixed coordinates.</summary>
    private void Compose(SKCanvas canvas, double seconds)
    {
        canvas.Clear(SKColors.Black);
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
