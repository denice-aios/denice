// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// One desktop run's frame loop on the main thread: it pumps Cocoa and Chromium, renders at most once per 60 Hz frame
/// slot of the run's <see cref="FrameClock"/>, submits each frame to the shared <see cref="RecordingPipeline"/>, rethrows a
/// graphics failure captured in a Chromium callback, bounds the browser's close, and keeps the frame statistics. It
/// reaches AppKit through <see cref="ICocoaEventLoop"/>, the GPU through <see cref="MacGpuWindow"/>, and the encoder
/// through the pipeline's <see cref="IVideoEncoder"/>, so it runs against fakes off the main thread.
/// </summary>
internal sealed class MacFrameLoop
{
    private static readonly TimeSpan BrowserCloseTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(1);
    private readonly IPlatformBrowser _browser;
    private readonly ICocoaEventLoop _cocoa;
    private readonly RecordingPipeline _recording;
    private readonly FrameStatistics _statistics;
    private readonly TimeProvider _clock;
    private readonly ICallbackFailures _graphics = CallbackFailures.Create();
    private MacGpuWindow? _window;
    private FrameClock? _frames;
    private bool _hasBrowserFrame;

    private MacFrameLoop(IPlatformBrowser browser, ICocoaEventLoop cocoa, RecordingPipeline recording, FrameStatistics statistics, TimeProvider clock)
    {
        _browser = browser;
        _cocoa = cocoa;
        _recording = recording;
        _statistics = statistics;
        _clock = clock;
    }

    /// <summary>Creates the loop for one run.</summary>
    /// <param name="browser">The browser it pumps and closes.</param>
    /// <param name="cocoa">The Cocoa event loop it pumps.</param>
    /// <param name="recording">The desktop's recording pipeline.</param>
    /// <param name="statistics">The counters this run adds to.</param>
    /// <param name="clock">The run's clock.</param>
    /// <returns>The loop.</returns>
    internal static MacFrameLoop Create(IPlatformBrowser browser, ICocoaEventLoop cocoa, RecordingPipeline recording, FrameStatistics statistics, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(cocoa);
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(clock);
        return new(browser, cocoa, recording, statistics, clock);
    }

    /// <summary>Opens the window this loop owns, starts the optional recording and renders the first frame.</summary>
    /// <param name="windows">Creates the GPU window.</param>
    /// <param name="recordingPath">The recording destination, or <see langword="null"/> for none.</param>
    /// <param name="encoders">Creates the encoder for a destination and size, capturing frames with the given copy.</param>
    internal void Open(Func<MacGpuWindow> windows, string? recordingPath, Func<string, int, int, Action<IPixelBuffer>, IVideoEncoder> encoders)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(encoders);
        _window = windows();
        MacGpuWindow window = _window;
        _frames = _recording.Start(_clock, recordingPath is null ? null : () => encoders(recordingPath, window.RecordingWidth, window.RecordingHeight, CopyRecordingFrame), ShowTitle);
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
                _graphics.ThrowIfFailed();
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
        if (!_frames!.TryNextFrame(out long frameIndex, out double seconds))
        {
            return;
        }

        long renderStart = _clock.GetTimestamp();
        _window!.Render(seconds);
        _statistics.RenderMilliseconds += _clock.GetElapsedTime(renderStart).TotalMilliseconds;
        _recording.RecordFrame(frameIndex);
        _statistics.Frames++;
    }

    /// <summary>Stops the recording taking frames and audio when the frames end, before the browser closes.</summary>
    internal void StopRecording() => _recording.StopIntake();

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

    /// <summary>Finalizes the recording; its failure becomes the recording error. The statistics keep its counts.</summary>
    internal void FinishRecording()
    {
        _recording.Finish();
        _statistics.CapturedVideoFrames = _recording.AcceptedFrames;
        _statistics.EncodedVideoFrames = _recording.EncodedFrames;
        _statistics.CaptureMilliseconds = _recording.CaptureMilliseconds;
        _statistics.HeldMilliseconds = _recording.HeldMilliseconds;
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
        if (buffer.IsNativePixmap || buffer.SharedTexture == 0)
        {
            _ = _graphics.Record(CallbackSites.BrowserFrame, new BrowserFrameException("The macOS compositor requires a borrowed IOSurface."));
            return;
        }

        try
        {
            _window?.CopyBrowserSurface(buffer.SharedTexture, format, width, height, visibleX, visibleY, visibleWidth, visibleHeight, popup);
            if (!popup)
            {
                _hasBrowserFrame = true;
            }
        }
        catch (Exception exception) when (_graphics.Record(CallbackSites.BrowserFrame, exception))
        {
            // A native callback cannot propagate a managed exception through Chromium: the failure is rethrown by the loop.
        }
    }

    /// <summary>Records the popup's placement.</summary>
    /// <param name="visible">Whether the popup is visible.</param>
    /// <param name="x">The horizontal position.</param>
    /// <param name="y">The vertical position.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    internal void OnPopup(bool visible, int x, int y, int width, int height) => _window?.Popup(visible, x, y, width, height);

    private void CopyRecordingFrame(IPixelBuffer pixelBuffer) => _window!.CopyRecordingFrame(pixelBuffer);

    private void ShowTitle(string title) => _window!.ShowTitle(title);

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
