// Copyright (c) Denice.ai. All rights reserved.

using Xilium.CefGlue;

namespace Denice.Desktop.Browser;

/// <summary>
/// The live CEF browser as the browser's state holds it: plain state, the CefGlue browser CEF handed over, or none in a
/// test. What is done with it is the registered <see cref="IBrowserView"/>'s.
/// </summary>
/// <param name="browser">The CEF browser wrapper CEF handed over, or null in a test.</param>
internal sealed class BrowserHandle(CefBrowser? browser)
{
    /// <summary>Gets the CEF browser wrapper, or null in a test.</summary>
    internal CefBrowser? Browser => browser;
}
