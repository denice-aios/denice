// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A CEF runtime with no CEF: it records each call in order and creates a browser handle with no native browser, so
/// the one browser's state machine runs on any OS. Its <see cref="View"/> is the browser view the test registers.
/// </summary>
internal sealed class FakeChromiumRuntime : IChromiumRuntime
{
    internal FakeChromiumRuntime() => View = new FakeBrowserView(Events);

    /// <summary>Gets every call in order.</summary>
    internal List<string> Events { get; } = [];

    /// <summary>Gets the state the browser was created with.</summary>
    internal BrowserState? State { get; private set; }

    /// <summary>Gets the handle of the created browser, null before one was created.</summary>
    internal BrowserHandle? Handle { get; private set; }

    /// <summary>Gets the browser view that records each call on the live browser into <see cref="Events"/>.</summary>
    internal FakeBrowserView View { get; }

    /// <summary>Gets or sets whether a failing creation still creates the browser before it throws.</summary>
    internal bool CreatesBeforeFailing { get; set; } = true;

    /// <summary>Gets or sets the failure creation throws.</summary>
    internal Exception? CreateFailure { get; set; }

    /// <summary>Gets or sets what one message loop pass does.</summary>
    internal Action? OnMessageLoop { get; set; }

    public void Load() => Events.Add("load");

    public void Initialize(string cachePath, int debugPort, string? graphicsAnnounce) => Events.Add($"initialize {cachePath} {debugPort} {graphicsAnnounce ?? "in-process"}");

    public void CreateBrowser(Uri url, BrowserState state)
    {
        Events.Add("create " + url.AbsoluteUri);
        State = state;
        if (CreateFailure is null || CreatesBeforeFailing)
        {
            Handle = new BrowserHandle(null);
            state.OnAfterCreated(Handle);
        }

        if (CreateFailure is { } failure)
        {
            throw failure;
        }
    }

    public void DoMessageLoopWork()
    {
        Events.Add("message loop");
        OnMessageLoop?.Invoke();
    }

    public void Shutdown() => Events.Add("shutdown");

    /// <summary>A browser view that records each call on a browser, and keeps the browsers it released.</summary>
    /// <param name="events">Where it records.</param>
    internal sealed class FakeBrowserView(List<string> events) : IBrowserView
    {
        /// <summary>Gets the browsers released, in order.</summary>
        internal List<BrowserHandle> Released { get; } = [];

        /// <summary>Gets each script run in a page, in order; kept apart from the events.</summary>
        internal List<string> Scripts { get; } = [];

        /// <summary>Gets or sets what closing does after it is recorded (CEF can close a browser at once, inside the call).</summary>
        internal Action? OnClose { get; set; }

        public void LoadUrl(BrowserHandle browser, string url) => events.Add("load url " + url);

        public void WasResized(BrowserHandle browser) => events.Add("resized");

        public void BeginFrame(BrowserHandle browser) => events.Add("begin frame");

        public void Close(BrowserHandle browser)
        {
            events.Add("close");
            OnClose?.Invoke();
        }

        public void MouseMove(BrowserHandle browser, int x, int y, bool leave) => events.Add($"move {x},{y} {leave}");

        public void MouseClick(BrowserHandle browser, int x, int y, int button, bool mouseUp, int clickCount) => events.Add($"click {x},{y} {button} {mouseUp} {clickCount}");

        public void MouseWheel(BrowserHandle browser, int x, int y, int deltaX, int deltaY) => events.Add($"wheel {x},{y} {deltaX},{deltaY}");

        public void RunScript(BrowserHandle browser, string script) => Scripts.Add(script);

        public void Release(BrowserHandle browser) => Released.Add(browser);
    }
}
