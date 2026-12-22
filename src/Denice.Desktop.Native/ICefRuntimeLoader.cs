// Copyright (c) Denice.ai. All rights reserved.

using Xilium.CefGlue;

namespace Denice.Desktop.Native;

/// <summary>
/// The one owner of the CEF library (native owner table row <c>libcef</c>): it loads the native CEF runtime each OS deploys
/// and binds the CEF binding to it, the same way on every OS, and it makes the CEF handlers that receive memory CEF lends
/// for one call, so that memory is read only here and reaches their targets as managed spans.
/// </summary>
public interface ICefRuntimeLoader
{
    /// <summary>Loads the native CEF library at <paramref name="library"/>, binds the CEF binding's imports to it and loads
    /// the CEF runtime; once per process.</summary>
    /// <param name="library">The deployed native CEF library.</param>
    void Load(string library);

    /// <summary>Makes the render handler of one browser, which forwards each CEF render call to <paramref name="target"/>.</summary>
    /// <param name="target">What receives the browser's render calls.</param>
    /// <returns>The handler to give CEF.</returns>
    CefRenderHandler CreateRenderHandler(ICefPaintTarget target);

    /// <summary>
    /// Makes the audio handler of one browser, which copies each packet CEF lends (one float pointer per channel, valid only
    /// during the call) into planar samples for <paramref name="target"/>.
    /// </summary>
    /// <param name="target">What receives the browser's audio.</param>
    /// <returns>The handler to give CEF.</returns>
    CefAudioHandler CreateAudioHandler(ICefAudioTarget target);

    /// <summary>
    /// Makes the DevTools message observer of one browser, which copies each method result CEF lends (UTF-8 JSON, valid only
    /// during the call) into a string for <paramref name="answered"/>: its message identifier, whether it succeeded, and its
    /// JSON result or error.
    /// </summary>
    /// <param name="answered">What receives the browser's DevTools method results.</param>
    /// <returns>The observer to register with the browser's host.</returns>
    CefDevToolsMessageObserver CreateDevToolsObserver(Action<int, bool, string> answered);
}
