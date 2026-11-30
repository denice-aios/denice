// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// The CEF process runtime the browser's state machine (<see cref="CefPlatformBrowser"/>) drives: the CefGlue calls and
/// handler shells (<see cref="CefChromiumRuntime"/>), which report CEF's callbacks into the <see cref="BrowserState"/>.
/// </summary>
internal interface IChromiumRuntime
{
    /// <summary>Loads the native CEF runtime; no Chromium stream exists yet.</summary>
    void Load();

    /// <summary>Initializes CEF in this process with the shared and the OS's settings and switches.</summary>
    /// <param name="cachePath">The selected browser profile directory.</param>
    /// <param name="debugPort">The optional localhost debugging port, or zero.</param>
    void Initialize(string cachePath, int debugPort);

    /// <summary>Creates the windowless browser, whose callbacks report into <paramref name="state"/>; it becomes <see cref="BrowserState.Browser"/>.</summary>
    /// <param name="url">The document URL.</param>
    /// <param name="state">The browser's state.</param>
    /// <param name="frames">The synchronous GPU consumer.</param>
    /// <param name="audio">The audio capture consumer.</param>
    void CreateBrowser(Uri url, BrowserState state, IPlatformBrowserFrameSink frames, IPlatformBrowserAudioSink audio);

    /// <summary>Runs pending CEF work on the main thread.</summary>
    void DoMessageLoopWork();

    /// <summary>Shuts CEF down after every browser has closed.</summary>
    void Shutdown();
}
