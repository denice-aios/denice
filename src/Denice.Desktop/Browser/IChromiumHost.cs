// Copyright (c) Denice.ai. All rights reserved.

using Xilium.CefGlue;

namespace Denice.Desktop.Browser;

/// <summary>
/// What one OS supplies to the one CEF browser (<see cref="CefPlatformBrowser"/>): its CEF settings and Chromium switches,
/// and how a GPU frame reaches the frame sink. The CEF library itself is loaded the same way on every OS
/// (<see cref="CefRuntimeLoader"/>). One class per OS (MacChromiumHost,
/// WindowsChromiumHost, LinuxChromiumHost). A test may wrap a host to add Chromium switches of its own (software
/// graphics, for one): the browser reads no environment variable or setting to choose them.
/// </summary>
internal interface IChromiumHost
{
    /// <summary>
    /// Gets the Chromium features the OS turns off. The browser joins them with its own into its one
    /// <c>--disable-features</c> switch, since a second switch of that name would replace the first.
    /// </summary>
    IReadOnlyList<string> DisabledFeatures { get; }

    /// <summary>Adds the OS's CEF settings to the shared ones, just before CefRuntime.Initialize.</summary>
    /// <param name="settings">The shared settings.</param>
    void ConfigureSettings(CefSettings settings);

    /// <summary>
    /// Adds the OS's Chromium switches after the shared ones, while CEF reads its command line during initialization;
    /// disabled features go in <see cref="DisabledFeatures"/>, not here.
    /// </summary>
    /// <param name="commandLine">The browser process command line.</param>
    void ConfigureCommandLine(CefCommandLine commandLine);

    /// <summary>Hands one accelerated frame's borrowed GPU buffer to the sink during CEF's paint callback.</summary>
    /// <param name="sink">The synchronous GPU consumer.</param>
    /// <param name="type">The view or popup layer.</param>
    /// <param name="info">CEF's borrowed paint information, valid only during the callback.</param>
    void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info);

    /// <summary>
    /// Gets CEF's own audio capture for the browser, or null: every shipped browser redirects Chromium's output streams
    /// instead and asks CEF for none.
    /// </summary>
    /// <param name="sink">The browser's audio sink, whose calls the browser contains at the native boundary.</param>
    /// <returns>The audio handler, or null for none.</returns>
    CefAudioHandler? CreateAudioHandler(IPlatformBrowserAudioSink sink) => null;
}
