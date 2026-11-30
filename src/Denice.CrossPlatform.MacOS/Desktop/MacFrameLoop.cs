// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// One desktop run's frame loop on the main thread: it pumps Cocoa and Chromium, renders at most once per 60 Hz frame
/// slot, submits each frame to the recording, rethrows a graphics failure captured in a Chromium callback, routes recorder
/// failures, bounds the browser's close, and keeps the frame statistics. It reaches AppKit through
/// <see cref="ICocoaEventLoop"/>, the GPU through <see cref="MacGpuWindow"/>, and the encoder through <see cref="Mp4Recorder"/>,
/// so it runs against fakes off the main thread.
/// </summary>
internal sealed class MacFrameLoop
{
    private const int FramesPerSecond = 60;
    private static readonly TimeSpan BrowserCloseTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(1);
    private readonly Lock _recordingLock;
    private readonly IPlatformBrowser _browser;
    private readonly ICocoaEventLoop _cocoa;
    private readonly RecorderAudioForwarder _recorderAudio;
    private readonly FrameStatistics _statistics;
    private readonly TimeProvider _clock;
    private MacGpuWindow? _window;
    private Mp4Recorder? _recorder;
    private bool _hasBrowserFrame;
    private Exception? _graphicsError;
    private long _captureOrigin;
    private long _lastFrameIndex = -1;

    private MacFrameLoop(IPlatformBrowser browser, ICocoaEventLoop cocoa, RecorderAudioForwarder recorderAudio, Lock recordingLock, FrameStatistics statistics, TimeProvider clock)
    {
        _browser = browser;
        _cocoa = cocoa;
        _recorderAudio = recorderAudio;
        _recordingLock = recordingLock;
        _statistics = statistics;
        _clock = clock;
    }

    /// <summary>Creates the loop for one run.</summary>
    /// <param name="browser">The browser it pumps and closes.</param>
    /// <param name="cocoa">The Cocoa event loop it pumps.</param>
    /// <param name="recorderAudio">The recorder's audio forwarder, which routes recording failures.</param>
    /// <param name="recordingLock">The gate shared with the audio forwarder.</param>
    /// <param name="statistics">The counters this run adds to.</param>
    /// <param name="clock">The run's clock.</param>
    /// <returns>The loop.</returns>
    internal static MacFrameLoop Create(IPlatformBrowser browser, ICocoaEventLoop cocoa, RecorderAudioForwarder recorderAudio, Lock recordingLock, FrameStatistics statistics, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(cocoa);
        ArgumentNullException.ThrowIfNull(recorderAudio);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(clock);
        return new(browser, cocoa, recorderAudio, recordingLock, statistics, clock);
    }

    /// <summary>Takes ownership of the window, starts the optional recording and renders the first frame.</summary>
    /// <param name="window">The GPU window this loop now owns.</param>
    /// <param name="recordingPath">The recording destination, or <see langword="null"/> for none.</param>
    /// <param name="recorders">Creates the recorder for a destination, size and clock.</param>
    internal void Open(MacGpuWindow window, string? recordingPath, Func<string, int, int, TimeProvider, Mp4Recorder> recorders)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(recorders);
        _window = window;
        if (recordingPath is not null)
        {
            _recorder = recorders(recordingPath, window.RecordingWidth, window.RecordingHeight, _clock);
            _recorderAudio.Attach(_recorder);
        }

        _captureOrigin = _recorder?.OriginTimestamp ?? _clock.GetTimestamp();
        RenderFrame();
    }

    /// <summary>Runs frames until the window closes, the browser closes, or the duration after the first application page ends.</summary>
    /// <param name="follower">Keeps the browser on the application session's current page.</param>
    /// <param name="durationSeconds">The run's duration from the first application page, or <see langword="null"/> for none.</param>
    internal void Run(ApplicationPageFollower follower, double? durationSeconds)
    {
        ArgumentNullException.ThrowIfNull(follower);
        while (_window!.IsOpen && !_browser.IsClosed
            && (!durationSeconds.HasValue || follower.FirstApplicationReady is not { } ready || _clock.GetElapsedTime(ready).TotalSeconds < durationSeconds.Value))
        {
            nint pool = _cocoa.CreatePool();
            try
            {
                PumpCocoa();
                _browser.Pump();
                ThrowGraphicsError();
                follower.Tick(_hasBrowserFrame);
                RenderFrame();
            }
            finally
            {
                _cocoa.ReleasePool(pool);
            }

            Task.Delay(PumpInterval, _clock).GetAwaiter().GetResult();
        }
    }

    /// <summary>Renders the frame for the current 60 Hz slot, unless that slot was already rendered, and records it.</summary>
    internal void RenderFrame()
    {
        double seconds = _clock.GetElapsedTime(_captureOrigin).TotalSeconds;
        long frameIndex = (long)(seconds * FramesPerSecond);
        if (frameIndex <= _lastFrameIndex)
        {
            return;
        }

        long renderStart = _clock.GetTimestamp();
        _window!.Render(seconds);
        _statistics.RenderMilliseconds += _clock.GetElapsedTime(renderStart).TotalMilliseconds;
        RecordFrame(frameIndex);
        _statistics.Frames++;
        _lastFrameIndex = frameIndex;
    }

    /// <summary>Stops the recording taking audio when the frames end, before the browser closes.</summary>
    internal void StopRecording() => _recorderAudio.StopRecording(_recorder?.FramesWritten ?? 0);

    /// <summary>Requests the browser's close and pumps until it closes; fails after ten seconds.</summary>
    /// <exception cref="IOException">Chromium did not close in time.</exception>
    internal void CloseBrowser()
    {
        if (_browser.IsClosed)
        {
            return;
        }

        _browser.RequestClose();
        long closing = _clock.GetTimestamp();
        while (!_browser.IsClosed && _clock.GetElapsedTime(closing) < BrowserCloseTimeout)
        {
            PumpCocoa();
            _browser.Pump();
            Task.Delay(PumpInterval, _clock).GetAwaiter().GetResult();
        }

        if (!_browser.IsClosed)
        {
            throw new IOException("Chromium did not close within ten seconds.");
        }
    }

    /// <summary>Finalizes the recording; the recorder's own failure becomes the recording error.</summary>
    internal void FinishRecording()
    {
        lock (_recordingLock)
        {
            if (_recorder is not { } recorder)
            {
                _statistics.CapturedVideoFrames = 0;
                _statistics.EncodedVideoFrames = 0;
                return;
            }

            using (recorder)
            {
                _recorderAudio.FinishRecording(recorder.Finish, IsRecorderFailure);
            }

            _statistics.CapturedVideoFrames = recorder.FramesWritten;
            _statistics.EncodedVideoFrames = recorder.EncodedFrames;
            _recorder = null;
        }
    }

    /// <summary>Disposes the window, if one was opened.</summary>
    internal void CloseWindow()
    {
        _window?.Dispose();
        _window = null;
    }

    /// <summary>Copies an accelerated Chromium frame; a failure is kept and rethrown by the frame loop.</summary>
    /// <param name="buffer">The borrowed GPU buffer.</param>
    /// <param name="format">The Chromium color type.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="visibleX">The visible horizontal offset.</param>
    /// <param name="visibleY">The visible vertical offset.</param>
    /// <param name="visibleWidth">The visible width.</param>
    /// <param name="visibleHeight">The visible height.</param>
    /// <param name="popup">Whether the frame is the popup's.</param>
    internal void OnAcceleratedFrame(scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
    {
        try
        {
            if (buffer.IsNativePixmap || buffer.SharedTexture == 0)
            {
                throw new ArgumentException("The macOS compositor requires a borrowed IOSurface.", nameof(buffer));
            }

            nint surface = buffer.SharedTexture;
            _window?.CopyBrowserSurface(surface, format, width, height, visibleX, visibleY, visibleWidth, visibleHeight, popup);
            if (!popup)
            {
                _hasBrowserFrame = true;
            }
        }
        catch (Exception exception) when (IsGraphicsFailure(exception))
        {
            // A native callback cannot propagate a managed exception through Chromium: the compositor's own failures are
            // kept and rethrown by the frame loop. Anything else is a defect, not a graphics failure, and is not caught.
            _graphicsError = exception;
        }
    }

    /// <summary>Records the popup's placement.</summary>
    /// <param name="visible">Whether the popup is visible.</param>
    /// <param name="x">The horizontal position.</param>
    /// <param name="y">The vertical position.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    internal void OnPopup(bool visible, int x, int y, int width, int height) => _window?.Popup(visible, x, y, width, height);

    private static bool IsRecorderFailure(Exception exception) => exception is IOException;

    // The compositor's failures: a frame that is not a borrowed IOSurface (ArgumentException), an unsupported color format
    // (InvalidOperationException), and an IOSurface the GPU cannot import (IOException).
    private static bool IsGraphicsFailure(Exception exception) => exception is ArgumentException or InvalidOperationException or IOException;

    private void RecordFrame(long frameIndex)
    {
        lock (_recordingLock)
        {
            if (_recorder is { } recorder)
            {
                _recorderAudio.RecordVideo(() => AppendFrame(recorder, frameIndex), () => recorder.FramesWritten > 0, IsRecorderFailure);
            }

            if (_recorderAudio.RecordingError is { } recordingError)
            {
                _window!.ReportRecordingError(recordingError);
            }
        }
    }

    private void AppendFrame(Mp4Recorder recorder, long frameIndex)
    {
        using IPixelBuffer? pixelBuffer = recorder.AcquireVideoBuffer(frameIndex);
        if (pixelBuffer is null)
        {
            return;
        }

        long copyStart = _clock.GetTimestamp();
        _window!.CopyRecordingFrame(pixelBuffer);
        _statistics.GpuCopyMilliseconds += _clock.GetElapsedTime(copyStart).TotalMilliseconds;
        long encodeStart = _clock.GetTimestamp();
        recorder.AppendVideoBuffer(pixelBuffer, frameIndex);
        _statistics.EncodeMilliseconds += _clock.GetElapsedTime(encodeStart).TotalMilliseconds;
    }

    private void ThrowGraphicsError()
    {
        if (_graphicsError is not null)
        {
            throw new IOException("Chromium GPU frame import failed.", _graphicsError);
        }
    }

    private void PumpCocoa()
    {
        while (true)
        {
            nint evt = _cocoa.NextEvent();
            if (evt == 0)
            {
                break;
            }

            _window?.HandleEvent(evt, _browser);
            _cocoa.SendEvent(evt);
        }

        _cocoa.UpdateWindows();
    }
}
