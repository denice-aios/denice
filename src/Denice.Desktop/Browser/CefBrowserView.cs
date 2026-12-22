// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Native;
using Xilium.CefGlue;

namespace Denice.Desktop.Browser;

/// <summary>The owner of <see cref="IBrowserView"/>: each call is one CefGlue call on the live browser the handle holds.</summary>
internal sealed class CefBrowserView : IBrowserView
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CefBrowserView"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal CefBrowserView()
    {
    }

    /// <inheritdoc />
    public void LoadUrl(BrowserHandle browser, string url) => Cef(browser).GetMainFrame().LoadUrl(url);

    /// <inheritdoc />
    public void WasResized(BrowserHandle browser) => Cef(browser).GetHost().WasResized();

    /// <inheritdoc />
    public void BeginFrame(BrowserHandle browser) => Cef(browser).GetHost().SendExternalBeginFrame();

    /// <inheritdoc />
    /// <remarks>
    /// The browser is hidden first, which stops Chromium capturing its frames, so the close and CEF's shutdown after it do
    /// not start while new frames are being copied back from the GPU. In single-process mode CEF's shutdown can free the GPU
    /// thread's scheduler while such a copy is still finishing, and the copy's cleanup then reads freed memory (exit 139,
    /// run 47495301543: viz::GmbVideoFramePoolContext's destructor in gpu::Scheduler::ScheduleTaskHelper during
    /// CefShutdown). Hiding narrows that race; a copy already in flight can still lose it.
    /// </remarks>
    public void Close(BrowserHandle browser)
    {
        CefBrowserHost host = Cef(browser).GetHost();
        host.WasHidden(true);
        host.CloseBrowser(true);
    }

    /// <inheritdoc />
    public void MouseMove(BrowserHandle browser, int x, int y, bool leave) =>
        Cef(browser).GetHost().SendMouseMoveEvent(new CefMouseEvent(x, y, CefEventFlags.None), leave);

    /// <inheritdoc />
    public void MouseClick(BrowserHandle browser, int x, int y, int button, bool mouseUp, int clickCount) =>
        Cef(browser).GetHost().SendMouseClickEvent(new CefMouseEvent(x, y, CefEventFlags.None), (CefMouseButtonType)button, mouseUp, clickCount);

    /// <inheritdoc />
    public void MouseWheel(BrowserHandle browser, int x, int y, int deltaX, int deltaY) =>
        Cef(browser).GetHost().SendMouseWheelEvent(new CefMouseEvent(x, y, CefEventFlags.None), deltaX, deltaY);

    /// <inheritdoc />
    public void RunScript(BrowserHandle browser, string script) => Cef(browser).GetMainFrame().ExecuteJavaScript(script, "denice-host", 0);

    /// <inheritdoc />
    public int Evaluate(BrowserHandle browser, string expression)
    {
        using CefDictionaryValue parameters = CefDictionaryValue.Create();
        _ = parameters.SetString("expression", expression);
        _ = parameters.SetBool("userGesture", true);
        _ = parameters.SetBool("awaitPromise", true);
        _ = parameters.SetBool("returnByValue", true);
        return Cef(browser).GetHost().ExecuteDevToolsMethod(0, "Runtime.evaluate", parameters);
    }

    /// <inheritdoc />
    public IDisposable ObserveDevTools(BrowserHandle browser, Action<int, bool, string> answered) =>
        Cef(browser).GetHost().AddDevToolsMessageObserver(ServiceLookup.Get<ICefRuntimeLoader>().CreateDevToolsObserver(answered));

    /// <inheritdoc />
    public void Release(BrowserHandle browser) => browser?.Browser?.Dispose();

    private static CefBrowser Cef(BrowserHandle browser) =>
        browser?.Browser ?? throw new ArgumentException("The handle holds no CEF browser.", nameof(browser));
}
