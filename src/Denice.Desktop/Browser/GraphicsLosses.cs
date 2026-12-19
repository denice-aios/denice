// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// The loss of Chromium's graphics process (the <see cref="GraphicsProcessReporter"/> saw it end), waiting for the
/// browser's thread, which replaces the browser: the page's offscreen view never draws again once its graphics process
/// died with a frame it was asked for still unanswered (CEF's view waits for that frame's answer, which never comes, before
/// it asks for another). One per process, made only in the assembly's Register method.
/// </summary>
internal sealed class GraphicsLosses : BrowserThreadRequest
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsLosses"/> class, with nothing asked. Made only in the
    /// assembly's Register method.
    /// </summary>
    internal GraphicsLosses()
    {
    }
}
