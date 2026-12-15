// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>A frame sink that logs the popup layer's changes.</summary>
internal sealed class PopupLog : IPlatformBrowserFrameSink
{
    /// <summary>Gets the popup calls, in order.</summary>
    internal List<string> Popups { get; } = [];

    /// <summary>Gets or sets the failure every call throws, or null.</summary>
    internal Exception? Failure { get; set; }

    /// <summary>Gets the accelerated frames received.</summary>
    internal int Frames { get; private set; }

    public void OnAcceleratedFrame(Handle frame, CefColorType format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
    {
        Frames++;
        if (Failure is { } failure)
        {
            throw failure;
        }
    }

    public void OnPopup(bool visible, int x, int y, int width, int height)
    {
        Popups.Add($"{visible} {x},{y} {width}x{height}");
        if (Failure is { } failure)
        {
            throw failure;
        }
    }
}
