// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Desktop;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Recording;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// Coordinates X11, EGL composition, the optional hardware encoder, the browser audio mixer and the stock CEF browser
/// lifetime. While recording, each frame is drawn exactly as without recording, at the window's pixel size, into an owned
/// texture that is presented 1:1 in the window and submitted to the shared <see cref="RecordingPipeline"/> at its slot on
/// the run's 60 Hz <see cref="FrameClock"/>, whose origin the audio track also uses. CUDA reads only GLES textures, never the EGL window surface, so the
/// presented frame lives in a texture while recording. The encoder's size is fixed when the recording starts, at the
/// window's even-aligned pixel size (as on macOS); a frame of another size, after a resize, is aspect-fitted into it.
/// </summary>
internal sealed class LinuxDesktop : IPlatformDesktop, IPlatformBrowserFrameSink, IPlatformBrowserAudioSink, IDisposable
{
    private readonly IPlatformBrowser _browser;
    private readonly BrowserMixer _audio;
    private readonly PageSpeech? _speech;
    private readonly string _baseDirectory;
    private readonly RecordingPipeline _recording = RecordingPipeline.Create();
    private readonly ICallbackFailures _graphicsFailures = CallbackFailures.Create();
    private LinuxGpuContext? _graphics;
    private LinuxSharedFrame? _main;
    private LinuxSharedFrame? _popup;
    private LinuxOwnedTexture? _presentation;
    private LinuxOwnedTexture? _resizedFrame;
    private FrameClock? _frames;
    private SKSizeI _recordingSize;
    private SKRect _mainVisible;
    private SKRect _popupVisible;
    private SKRect _popupDestination;
    private bool _popupShown;
    private bool _hasMain;
    private bool _hasPopup;
    private long _presentedFrames;
    private long _imports;
    private string _renderer = string.Empty;

    private LinuxDesktop(IPlatformBrowser browser, BrowserMixer audio, PageSpeech? speech, string baseDirectory)
    {
        _browser = browser;
        _audio = audio;
        _speech = speech;
        _baseDirectory = baseDirectory;
    }

    /// <inheritdoc />
    public string? LastRecordingError => _recording.RecordingError;

    /// <inheritdoc />
    public string? LastAudioError => _recording.AudioError;

    /// <inheritdoc />
    public string LastFrameStatistics => string.Create(CultureInfo.InvariantCulture, $"Renderer: {_renderer}. Presented {_presentedFrames} frames; copied {_imports} CEF DMA-BUF frames. Recorded {_recording.EncodedFrames} video frames including holds at {_recordingSize.Width}x{_recordingSize.Height}; dropped {_recording.DroppedFrames} while the encoder was busy. Browser audio: {(LastAudioError is { } audioError ? "FAILED: " + audioError : "no failures.")}");

    /// <inheritdoc />
    public int Run(IApplicationSession application, string? recordingPath, double? durationSeconds, TimeProvider clock, string browserCachePath, int browserDebugPort, TimeSpan browserGpuCopyTimeout)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(clock);
        _recording.Reset();
        if (_graphics is not null)
        {
            throw new InvalidOperationException("A prior Linux desktop lifetime has not finished shutdown.");
        }

        ResetRun();
        bool startAttempted = false;
        try
        {
            // X11 startup trapping is finished and restored before CefInitialize.
            _graphics = LinuxGpuContext.Create(OrbScene.Width, OrbScene.Height, _graphicsFailures);
            _renderer = _graphics.Renderer;
            _main = LinuxSharedFrame.Create(_graphics);
            _popup = LinuxSharedFrame.Create(_graphics);
            StartRecording(recordingPath, clock);
            _graphics.Window.AttachBrowser(_browser);
            Render();

            // The browser's audio output plays before CEF loads, so Chromium's first stream is pulled from its first sample,
            // and an output that cannot start fails the run here.
            _audio.Start(clock);
            _recording.MixerStarted();

            // Page speech, when there is a speech engine, is served by the application server from before the browser starts.
            _speech?.Start(application, clock);
            startAttempted = true;
            _browser.Start(application.StartupPage, OrbScene.Width, OrbScene.Height, this, this, browserCachePath, browserDebugPort);
            RunFrames(new ApplicationPageFollower(application, _browser, clock), durationSeconds, clock);

            // The run's frames have ended: the recording takes no more audio, and one with no video frame failed to start.
            _recording.StopIntake();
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

        _resizedFrame?.Dispose();
        _presentation?.Dispose();
        _main?.Dispose();
        _popup?.Dispose();
        _graphics?.Dispose();
        _frames = null;
        _resizedFrame = null;
        _presentation = null;
        _main = null;
        _popup = null;
        _graphics = null;
    }

    /// <inheritdoc />
    public void OnAcceleratedFrame(scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
    {
        // Checked conditions are recorded without being thrown; the frame loop rethrows the first failure.
        if (visibleX < 0 || visibleY < 0 || visibleWidth <= 0 || visibleHeight <= 0
            || (long)visibleX + visibleWidth > width || (long)visibleY + visibleHeight > height)
        {
            _ = _graphicsFailures.Record(CallbackSites.BrowserFrame, new BrowserFrameException("CEF supplied a visible rectangle outside its coded GPU frame."));
            return;
        }

        if ((popup ? _popup : _main) is not { } importer)
        {
            _ = _graphicsFailures.Record(CallbackSites.BrowserFrame, new BrowserFrameException("The Linux GPU importer is unavailable."));
            return;
        }

        try
        {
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
        catch (Exception error) when (_graphicsFailures.Record(CallbackSites.BrowserFrame, error))
        {
            // A managed exception must not unwind into Chromium; the frame loop rethrows it.
        }
    }

    /// <inheritdoc />
    public void OnPopup(bool visible, int x, int y, int width, int height)
    {
        _popupShown = visible;
        _popupDestination = new SKRect(x, y, x + width, y + height);
    }

    /// <inheritdoc />
    public void OnAudioStarted(int channels, int sampleRate) => _recording.AudioStarted(channels, sampleRate);

    /// <inheritdoc />
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts) => _recording.AudioPacket(planarSamples, frames, pts);

    /// <inheritdoc />
    public void OnAudioStopped() => _recording.AudioStopped();

    /// <inheritdoc />
    public void OnAudioError(string message) => _recording.AudioFailed(message);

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
        _graphicsFailures.Reset();
        _presentedFrames = 0;
        _imports = 0;
        _recordingSize = default;
        _hasMain = false;
        _hasPopup = false;
        _popupShown = false;
    }

    /// <summary>
    /// Creates the optional encoder at the window's pixel size and attaches it to the pipeline before the browser starts;
    /// the run's frame timeline starts with it.
    /// </summary>
    /// <remarks>An encoder that cannot start, its audio track included, ends the run with its error.</remarks>
    private void StartRecording(string? recordingPath, TimeProvider clock)
    {
        LinuxGpuContext graphics = _graphics!;
        if (recordingPath is not null)
        {
            _recordingSize = EncoderSize.Even(graphics.Window.Size);
        }

        _frames = _recording.Start(clock, recordingPath is null ? null : () => LinuxVideoEncoder.Create(graphics, _baseDirectory, recordingPath, _recordingSize.Width, _recordingSize.Height, RecordedTexture), graphics.Window.ShowTitle);
    }

    /// <summary>
    /// Submits the composed frame at its 60 Hz slot. A frame the busy encoder cannot take yet is dropped, never renumbered:
    /// the next frame keeps its own later time, and the held frame fills the gap.
    /// </summary>
    private void RecordFrame(long frameIndex)
    {
        _recording.RecordFrame(frameIndex);

        // The encoder's CUDA interop works on the GLES texture outside Skia, so Skia must not trust its cached GL state.
        _graphics!.Egl.ResetSkia();
    }

    /// <summary>Captures the presented frame at the recording size, when the encoder takes a frame.</summary>
    private LinuxOwnedTexture RecordedTexture() => RecordingFrame(_presentation!);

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

    private void RunFrames(ApplicationPageFollower follower, double? durationSeconds, TimeProvider clock)
    {
        LinuxGpuContext graphics = _graphics!;
        while (!graphics.Window.CloseRequested && !_browser.IsClosed)
        {
            graphics.Window.Pump();
            _browser.Pump();
            _graphicsFailures.ThrowIfFailed();
            follower.Tick(_hasMain);
            if (follower.FirstApplicationReady is { } ready && durationSeconds.HasValue && clock.GetElapsedTime(ready).TotalSeconds >= durationSeconds.Value)
            {
                break;
            }

            Render();
            Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
        }
    }

    private void Render()
    {
        LinuxGpuContext graphics = _graphics!;
        SKSizeI size = graphics.Window.Size;
        if (size.Width <= 0 || size.Height <= 0 || graphics.Window.CloseRequested || !_frames!.TryNextFrame(out long index, out double seconds))
        {
            return;
        }

        using SKSurface target = graphics.CreateWindowTarget();
        if (!_recording.IsRecording)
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
            RecordFrame(index);
        }

        graphics.Present();
        _presentedFrames++;
    }

    /// <summary>Draws the window's frame: the scene, the browser view and a shown popup, aspect-fitted into its pixel size.</summary>
    private void Compose(SKCanvas canvas, SKSizeI size, double seconds)
    {
        Fit(canvas, OrbScene.Width, OrbScene.Height, size);
        _graphics!.Egl.DrawOrb(canvas, seconds);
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
}
