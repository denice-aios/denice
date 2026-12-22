// Copyright (c) Denice.ai. All rights reserved.

using Xilium.CefGlue;

namespace Denice.Desktop.Native;

/// <summary>
/// One browser's CEF DevTools message observer: each method result, which CEF lends as UTF-8 JSON for the call only, is
/// copied into a string (<see cref="CefRuntimeLoader.CopyUtf8"/>) and handed on with its message identifier and success.
/// No DevTools event is asked for, so events are let pass.
/// </summary>
/// <param name="answered">What receives each result: its identifier, whether it succeeded, and its JSON result or error.</param>
internal sealed class CefDevToolsResults(Action<int, bool, string> answered) : CefDevToolsMessageObserver
{
    /// <inheritdoc />
    protected override bool OnDevToolsMessage(CefBrowser browser, nint message, int messageSize) => false;

    /// <inheritdoc />
    protected override void OnDevToolsMethodResult(CefBrowser browser, int messageId, bool success, nint result, int resultSize) =>
        answered(messageId, success, CefRuntimeLoader.CopyUtf8(result, resultSize));

    /// <inheritdoc />
    protected override void OnDevToolsEvent(CefBrowser browser, string method, nint parameters, int parametersSize)
    {
    }

    /// <inheritdoc />
    protected override void OnDevToolsAgentAttached(CefBrowser browser)
    {
    }

    /// <inheritdoc />
    protected override void OnDevToolsAgentDetached(CefBrowser browser)
    {
    }
}
