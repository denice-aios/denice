// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The shared test frame sink: it records every accelerated frame in a <see cref="FrameLog"/>, then hands the frame and
/// popup changes to the test's handlers, if any (a fixture that draws or imports frames passes its own).
/// </summary>
internal sealed class RecordingFrameSink : IPlatformBrowserFrameSink
{
    private readonly FrameLog log;
    private readonly AcceleratedFrameHandler? frame;
    private readonly Action<bool, int, int, int, int>? popup;

    private RecordingFrameSink(FrameLog log, AcceleratedFrameHandler? frame, Action<bool, int, int, int, int>? popup)
    {
        this.log = log;
        this.frame = frame;
        this.popup = popup;
    }

    /// <summary>Creates a sink that only records the frames it receives.</summary>
    /// <param name="log">Where the frames are recorded.</param>
    /// <returns>The frame sink.</returns>
    public static IPlatformBrowserFrameSink Create(FrameLog log) => new RecordingFrameSink(log ?? throw new ArgumentNullException(nameof(log)), null, null);

    /// <summary>Creates a sink that records each frame, then passes it to a handler; popup changes are ignored.</summary>
    /// <param name="log">Where the frames are recorded.</param>
    /// <param name="frame">The handler of each accelerated frame.</param>
    /// <returns>The frame sink.</returns>
    public static IPlatformBrowserFrameSink Create(FrameLog log, AcceleratedFrameHandler frame) =>
        new RecordingFrameSink(log ?? throw new ArgumentNullException(nameof(log)), frame ?? throw new ArgumentNullException(nameof(frame)), null);

    /// <summary>Creates a sink that records each frame, then passes it to a handler, and passes popup changes to another.</summary>
    /// <param name="log">Where the frames are recorded.</param>
    /// <param name="frame">The handler of each accelerated frame.</param>
    /// <param name="popup">The handler of each popup change: visible, x, y, width and height.</param>
    /// <returns>The frame sink.</returns>
    public static IPlatformBrowserFrameSink Create(FrameLog log, AcceleratedFrameHandler frame, Action<bool, int, int, int, int> popup) =>
        new RecordingFrameSink(log ?? throw new ArgumentNullException(nameof(log)), frame ?? throw new ArgumentNullException(nameof(frame)), popup ?? throw new ArgumentNullException(nameof(popup)));

    /// <inheritdoc />
    public void OnAcceleratedFrame(Handle frame, CefColorType format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
    {
        log.Record((int)format, width, height, popup);
        this.frame?.Invoke(frame, format, width, height, visibleX, visibleY, visibleWidth, visibleHeight, popup);
    }

    /// <inheritdoc />
    public void OnPopup(bool visible, int x, int y, int width, int height) => popup?.Invoke(visible, x, y, width, height);
}
