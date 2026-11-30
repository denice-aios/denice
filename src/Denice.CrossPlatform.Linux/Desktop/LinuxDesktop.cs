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
/// lifetime. While recording, each frame is drawn exactly as without recording, at the window's pixel size, into an owned
/// texture that is presented 1:1 in the window and submitted to the recorder with its 60 Hz slot time from the recorder's
/// origin, the origin the audio track also uses. CUDA reads only GLES textures, never the EGL window surface, so the
/// presented frame lives in a texture while recording. The encoder's size is fixed when the recording starts, at the
/// window's even-aligned pixel size (as on macOS); a frame of another size, after a resize, is aspect-fitted into it.
/// </summary>
internal sealed class LinuxDesktop : IPlatformDesktop, IPlatformBrowserFrameSink, IPlatformBrowserAudioSink, IDisposable
{
    private const int FramesPerSecond = 60;
    private const ulong NanosecondsPerSecond = 1_000_000_000;
    private readonly Lock _recordingLock = new();
    private readonly IPlatformBrowser _browser;
    private readonly BrowserMixer _audio;
    private readonly PageSpeech? _speech;
    private readonly string _baseDirectory;
    private readonly RecorderAudioForwarder _recorderAudio;
    private LinuxGpuContext? _graphics;
    private LinuxSharedFrame? _main;
    private LinuxSharedFrame? _popup;
    private OrbScene? _scene;
    private LinuxOwnedTexture? _presentation;
    private LinuxOwnedTexture? _resizedFrame;
    private LinuxVideoRecorder? _recorder;
    private SKSizeI _recordingSize;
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

    private LinuxDesktop(IPlatformBrowser browser, BrowserMixer audio, PageSpeech? speech, string baseDirectory)
    {
        _browser = browser;
        _audio = audio;
        _speech = speech;
        _baseDirectory = baseDirectory;
        _recorderAudio = RecorderAudioForwarder.Create(_recordingLock);
    }

    /// <inheritdoc />
    public string? LastRecordingError => _recorderAudio.RecordingError;

    /// <inheritdoc />
    public string? LastAudioError => _recorderAudio.AudioError;

    /// <inheritdoc />
    public string LastFrameStatistics => string.Create(CultureInfo.InvariantCulture, $"Renderer: {_renderer}. Presented {_frames} frames; copied {_imports} CEF DMA-BUF frames. Recorded {_recordedFrames} video frames at {_recordingSize.Width}x{_recordingSize.Height}; skipped {_skippedRecordingFrames} while the encoder was busy. Browser audio: {(LastAudioError is { } audioError ? "FAILED: " + audioError : "no failures.")}");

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
            _recorderAudio.MixerStarted();

            // Page speech, when there is a speech engine, is served by the application server from before the browser starts.
            _speech?.Start(application, clock);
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

            // After CEF shutdown: page speech is detached, closing its connections, before the mixer it plays through.
            _speech?.Stop();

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
        _resizedFrame?.Dispose();
        _presentation?.Dispose();
        _scene?.Dispose();
        _main?.Dispose();
        _popup?.Dispose();
        _graphics?.Dispose();
        _recorder = null;
        _resizedFrame = null;
        _presentation = null;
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
        return Create(baseDirectory, audio, CreateSpeech(baseDirectory, audio));
    }

    /// <summary>Creates the Linux desktop on a given browser mixer with the given page speech over that mixer.</summary>
    /// <param name="baseDirectory">The application's base directory, which holds the packaged media runtime the recorder loads.</param>
    /// <param name="audio">The stopped browser mixer.</param>
    /// <param name="speech">The page speech over <paramref name="audio"/>, which the run starts and stops, or null for none.</param>
    /// <returns>The desktop with its browser and audio mixer collaborators.</returns>
    internal static IPlatformDesktop Create(string baseDirectory, BrowserMixer audio, PageSpeech? speech)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);
        ArgumentNullException.ThrowIfNull(audio);
        return new LinuxDesktop(CefPlatformBrowser.Create(audio, speech), audio, speech, baseDirectory);
    }

    private static PageSpeech? CreateSpeech(string baseDirectory, BrowserMixer audio)
    {
        // Page speech exists only with a speech engine; none is shipped, so normal builds load no speech extension.
        if (LinuxSpeechEngines.Create() is not { } engine)
        {
            return null;
        }

        CrossPlatformAdapters adapters = CrossPlatformAdapters.Create();
        return new PageSpeech(engine, audio.Core, adapters.FileSystem, adapters.Random, baseDirectory);
    }

    private static bool IsRecorderFailure(Exception exception) => exception is IOException or InvalidOperationException or TimeoutException;

    private static ulong FrameTime(long frameIndex) => checked((ulong)frameIndex * NanosecondsPerSecond / FramesPerSecond);

    /// <summary>Clears a target and maps a source's coordinates into it, centered and aspect-fitted.</summary>
    private static void Fit(SKCanvas canvas, float sourceWidth, float sourceHeight, SKSizeI target)
    {
        canvas.Clear(SKColors.Black);
        float scale = Math.Min(target.Width / sourceWidth, target.Height / sourceHeight);
        canvas.Translate((target.Width - (sourceWidth * scale)) / 2, (target.Height - (sourceHeight * scale)) / 2);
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
        _recordingSize = default;
        _hasMain = false;
        _hasPopup = false;
        _popupShown = false;
    }

    /// <summary>Creates the optional recorder at the window's pixel size and attaches it before the browser starts.</summary>
    /// <remarks>A recorder that cannot start, its audio track included, ends the run with its error.</remarks>
    private void StartRecording(string? recordingPath, TimeProvider clock)
    {
        if (recordingPath is null)
        {
            return;
        }

        LinuxGpuContext graphics = _graphics!;
        _recordingSize = EncoderSize.Even(graphics.Window.Size);
        _recorder = LinuxVideoRecorder.Create(graphics, _baseDirectory, recordingPath, _recordingSize.Width, _recordingSize.Height, clock);
        _recorderAudio.Attach(_recorder);
    }

    /// <summary>
    /// Submits the composed frame at its 60 Hz slot time. A frame the busy encoder cannot take yet is skipped, never
    /// renumbered: the next frame keeps its own later time.
    /// </summary>
    private void RecordFrame(LinuxOwnedTexture presentation, long frameIndex)
    {
        if (_recorder is not { } recorder)
        {
            return;
        }

        LinuxOwnedTexture frame = RecordingFrame(presentation);

        ulong timestamp = FrameTime(frameIndex);
        ulong duration = FrameTime(frameIndex + 1) - timestamp;
        _recorderAudio.RecordVideo(
            () =>
            {
                if (!recorder.TryAppend(frame, timestamp, duration))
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
        if (_recorder is null)
        {
            Compose(target.Canvas, size, seconds);
            target.Flush();
        }
        else
        {
            // Recording: the same frame at the same size, drawn into a texture CUDA can read and presented 1:1.
            LinuxOwnedTexture presentation = PresentationTexture(size);
            Compose(presentation.Surface.Canvas, size, seconds);
            presentation.Surface.Flush();
            using (SKImage image = presentation.Surface.Snapshot())
            {
                target.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
            }

            target.Flush();
            RecordFrame(presentation, index);
        }

        graphics.Present();
        _lastFrame = index;
        _frames++;
    }

    /// <summary>Draws the window's frame: the scene, the browser view and a shown popup, aspect-fitted into its pixel size.</summary>
    private void Compose(SKCanvas canvas, SKSizeI size, double seconds)
    {
        Fit(canvas, OrbScene.Width, OrbScene.Height, size);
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

    /// <summary>Returns the presentation texture at the window's current pixel size, replacing it after a resize.</summary>
    private LinuxOwnedTexture PresentationTexture(SKSizeI size)
    {
        if (_presentation is { } current && current.Width == size.Width && current.Height == size.Height)
        {
            return current;
        }

        // The recorder copies each frame synchronously, so no consumer still retains the previous texture.
        _presentation?.Dispose();
        _presentation = null;
        _presentation = LinuxOwnedTexture.Create(_graphics!, size.Width, size.Height);
        return _presentation;
    }

    /// <summary>
    /// Returns the frame the encoder records: the presented texture itself at the recording size, or, after a resize or an
    /// odd window dimension, that frame aspect-fitted into a texture of the recording size.
    /// </summary>
    private LinuxOwnedTexture RecordingFrame(LinuxOwnedTexture presentation)
    {
        if (presentation.Width == _recordingSize.Width && presentation.Height == _recordingSize.Height)
        {
            return presentation;
        }

        _resizedFrame ??= LinuxOwnedTexture.Create(_graphics!, _recordingSize.Width, _recordingSize.Height);
        SKCanvas canvas = _resizedFrame.Surface.Canvas;
        canvas.Save();
        Fit(canvas, presentation.Width, presentation.Height, _recordingSize);
        using (SKImage image = presentation.Surface.Snapshot())
        {
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
        }

        canvas.Restore();
        _resizedFrame.Surface.Flush();
        return _resizedFrame;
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
