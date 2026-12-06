// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The pump of a fixture that drives a browser without the desktop's frame clock: the browser draws only the frames it is
/// asked for, so each pump also asks for one.
/// </summary>
internal static class BrowserFramePump
{
    /// <summary>Runs the browser's pending work and asks it for its next frame.</summary>
    /// <param name="browser">The browser.</param>
    internal static void PumpAndBeginFrame(this IPlatformBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        browser.Pump();
        browser.BeginFrame();
    }
}
