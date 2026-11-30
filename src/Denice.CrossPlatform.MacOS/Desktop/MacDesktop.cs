// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// Coordinates the lifetime of one desktop run: the Cocoa application, the GPU window, the browser and its audio, and the
/// MP4. The per-frame work belongs to <see cref="MacFrameLoop"/>.
/// </summary>
internal sealed class MacDesktop : IPlatformDesktop, IPlatformBrowserFrameSink, IPlatformBrowserAudioSink
{
    private readonly Lock _recordingLock = new();
    private readonly IPlatformBrowser _browser;
    private readonly Browser.BrowserAudioMixer _audio;
    private readonly RecorderAudioForwarder _recorderAudio;
    private readonly FrameStatistics _statistics = FrameStatistics.Create();
    private readonly BrowserGraphicsCheck _graphics;
    private MacFrameLoop? _frames;

    private MacDesktop(IPlatformBrowser browser, Browser.BrowserAudioMixer audio, BrowserGraphicsCheck graphics)
    {
        _browser = browser;
        _audio = audio;
        _graphics = graphics;
        _recorderAudio = RecorderAudioForwarder.Create(_recordingLock);
    }

    /// <inheritdoc />
    public string? LastRecordingError => _recorderAudio.RecordingError;

    /// <inheritdoc />
    public string? LastAudioError => _recorderAudio.AudioError;

    /// <inheritdoc />
    public string LastFrameStatistics => _statistics.Describe(LastAudioError);

    /// <inheritdoc />
    public int Run(IApplicationSession application, string? recordingPath, double? durationSeconds, TimeProvider clock, string browserCachePath, int browserDebugPort, TimeSpan browserGpuCopyTimeout)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(clock);

        // Before any window or CEF: on a Mac whose graphics Chromium's Metal renderer refuses, CEF would end the process
        // with SIGTRAP, so the run ends here with the reason instead.
        _graphics.EnsureSupported();
        _recorderAudio.Reset();
        ICocoaEventLoop cocoa = CocoaEventLoop.Create();
        nint lifetimePool = cocoa.CreatePool();
        MacFrameLoop frames = MacFrameLoop.Create(_browser, cocoa, _recorderAudio, _recordingLock, _statistics, clock);
        _frames = frames;
        bool browserStarted = false;
        try
        {
            frames.Open(MacGpuWindow.Create(), recordingPath, (path, width, height, recordingClock) => Mp4Recorder.Create(path, width, height, recordingClock));

            // The browser's audio output plays before CEF loads, so Chromium's first stream is pulled from its first sample.
            _audio.Start(clock);
            _recorderAudio.MixerStarted();
            _browser.Start(application.StartupPage, MacGpuWindow.Width, MacGpuWindow.Height, this, this, browserCachePath, browserDebugPort);
            browserStarted = true;
            frames.Run(new ApplicationPageFollower(application, _browser, clock), durationSeconds);

            // Stop the session before the browser closes and the recording finalizes, so no retry navigates after close.
            application.RequestStop();
            frames.StopRecording();
            frames.CloseBrowser();
            return 0;
        }
        finally
        {
            application.RequestStop();
            frames.FinishRecording();

            if (browserStarted || !_browser.IsClosed)
            {
                ShutdownBrowser(frames);
            }

            // Only after CEF shutdown: no Chromium audio unit can still call into the mixer.
            _audio.Dispose();
            frames.CloseWindow();
            _frames = null;
            cocoa.ReleasePool(lifetimePool);
        }
    }

    /// <inheritdoc />
    public void OnAcceleratedFrame(scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup) =>
        _frames?.OnAcceleratedFrame(in buffer, format, width, height, visibleX, visibleY, visibleWidth, visibleHeight, popup);

    /// <inheritdoc />
    public void OnPopup(bool visible, int x, int y, int width, int height) => _frames?.OnPopup(visible, x, y, width, height);

    /// <inheritdoc />
    public void OnAudioStarted(int channels, int sampleRate) => _recorderAudio.Started(channels, sampleRate);

    /// <inheritdoc />
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts) => _recorderAudio.Packet(planarSamples, frames, pts);

    /// <inheritdoc />
    public void OnAudioStopped() => _recorderAudio.Stopped();

    /// <inheritdoc />
    public void OnAudioError(string message) => _recorderAudio.Failed(message);

    /// <summary>Creates the desktop with its browser collaborator.</summary>
    /// <returns>The created object or native operation result.</returns>
    /// <remarks>
    /// The browser graphics check reads the machine model through the macOS system-information owner and the GPU through
    /// the Metal probe. A method cannot take the container's <see cref="IPlatformSystem"/> as a parameter (DN0031), so the
    /// desktop gets its own instance of the same one owner class, which holds no state.
    /// </remarks>
    internal static IPlatformDesktop Create()
    {
        var audio = Browser.BrowserAudioMixer.Create();
        var graphics = new BrowserGraphicsCheck(Posix.PosixSystem.Create(), Hardware.Desktop.MetalRendererProbe.Create());
        return new MacDesktop(CrossPlatform.Browser.CefPlatformBrowser.Create(audio), audio, graphics);
    }

    private void ShutdownBrowser(MacFrameLoop frames)
    {
        frames.CloseBrowser();
        LogAudioDiagnostics("before CefRuntime.Shutdown");
        _browser.Shutdown();
        LogAudioDiagnostics("after CefRuntime.Shutdown");
    }

    [Conditional("DENICE_AUDIO_DIAGNOSTICS")]
    [SuppressMessage("Performance", "CA1822", Justification = "Uses instance data in diagnostic builds (DeniceAudioDiagnostics); empty otherwise.")]
    private void LogAudioDiagnostics(string stage)
    {
#if DENICE_AUDIO_DIAGNOSTICS
        string mixer = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"cycles={_audio.Cycles}, last cycle frames={_audio.LastCycleFrames}, registered={_audio.RegisteredStreams}, speech queued/mixed={_audio.SpeechFramesQueued}/{_audio.SpeechFramesMixed}, failure={_audio.Failure ?? "none"}");
        MacNative.LogProof(MacNative.Text($"DENICE audio diagnostics {stage}: {Browser.AudioOutputRedirection.Report}; speech: {Browser.SpeechRedirection.Report}; mixer: {mixer}; events: {Browser.AudioDiagnostics.Events}"));
        if (stage.StartsWith("after", StringComparison.Ordinal))
        {
            foreach (string line in _audio.DescribeCycles(0, long.MaxValue))
            {
                MacNative.LogProof(MacNative.Text(line));
            }
        }
#endif
    }
}
