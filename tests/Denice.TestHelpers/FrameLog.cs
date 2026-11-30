// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.TestHelpers;

/// <summary>
/// What a recording frame sink (the per-OS spec tests' <c>RecordingFrameSink</c>) has received: the number of accelerated
/// frames and the last one's format, coded size and layer. The browser calls its frame sink on the thread that pumps it, so a test reads this on that thread.
/// </summary>
public sealed class FrameLog
{
    /// <summary>Gets the number of accelerated frames received, of both layers.</summary>
    public int Frames { get; private set; }

    /// <summary>Gets the CEF color format of the last frame.</summary>
    public int LastFormat { get; private set; }

    /// <summary>Gets the coded width of the last frame.</summary>
    public int LastWidth { get; private set; }

    /// <summary>Gets the coded height of the last frame.</summary>
    public int LastHeight { get; private set; }

    /// <summary>Gets a value indicating whether the last frame belonged to the popup layer.</summary>
    public bool LastPopup { get; private set; }

    /// <summary>Records one accelerated frame.</summary>
    /// <param name="format">The CEF color format.</param>
    /// <param name="width">The coded width.</param>
    /// <param name="height">The coded height.</param>
    /// <param name="popup">Whether it belongs to the popup layer.</param>
    public void Record(int format, int width, int height, bool popup)
    {
        Frames++;
        LastFormat = format;
        LastWidth = width;
        LastHeight = height;
        LastPopup = popup;
    }
}
