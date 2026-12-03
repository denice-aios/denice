// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A CEF runtime with no CEF: every call the browser makes on it, and on the browser it creates, is written to one ordered
/// event log, and the browser's <see cref="BrowserState"/> is kept so a test can play CEF's callbacks into it.
/// </summary>
internal sealed class FakeChromiumRuntime : IChromiumRuntime
{
    /// <summary>Gets the ordered calls.</summary>
    internal List<string> Events { get; } = [];

    /// <summary>Gets the state the browser handed to CreateBrowser.</summary>
    internal BrowserState? State { get; private set; }

    /// <summary>Gets the frame sink the browser handed to CreateBrowser.</summary>
    internal IPlatformBrowserFrameSink? Frames { get; private set; }

    /// <summary>Gets the live browser CreateBrowser made, if any.</summary>
    internal FakeBrowserView? View { get; private set; }

    /// <summary>Gets or sets a value indicating whether CreateBrowser makes the browser (as OnAfterCreated would) before it fails.</summary>
    internal bool CreatesBeforeFailing { get; set; } = true;

    /// <summary>Gets or sets the failure CreateBrowser throws, or null.</summary>
    internal Exception? CreateFailure { get; set; }

    /// <summary>Gets or sets work run on each message-loop pass, as CEF's callbacks would run.</summary>
    internal Action? OnMessageLoop { get; set; }

    /// <inheritdoc />
    public void Load() => Events.Add("load");

    /// <inheritdoc />
    public void Initialize(string cachePath, int debugPort) => Events.Add($"initialize {cachePath} {debugPort}");

    /// <inheritdoc />
    public void CreateBrowser(Uri url, BrowserState state, IPlatformBrowserFrameSink frames, IPlatformBrowserAudioSink audio)
    {
        Events.Add("create " + url.AbsoluteUri);
        State = state;
        Frames = frames;
        if (CreateFailure is null || CreatesBeforeFailing)
        {
            View = new FakeBrowserView(Events);
            state.OnAfterCreated(View);
        }

        if (CreateFailure is { } failure)
        {
            throw failure;
        }
    }

    /// <inheritdoc />
    public void DoMessageLoopWork()
    {
        Events.Add("message loop");
        OnMessageLoop?.Invoke();
    }

    /// <inheritdoc />
    public void Shutdown() => Events.Add("shutdown");

    /// <summary>The live browser, logging what the state machine asks of it.</summary>
    /// <param name="events">The shared event log.</param>
    internal sealed class FakeBrowserView(List<string> events) : IBrowserView
    {
        /// <summary>Gets a value indicating whether CEF released the browser.</summary>
        internal bool Disposed { get; private set; }

        public void LoadUrl(string url) => events.Add("load url " + url);

        public void WasResized() => events.Add("resized");

        public void BeginFrame() => events.Add("begin frame");

        public void Close() => events.Add("close");

        public void MouseMove(int x, int y, bool leave) => events.Add($"move {x},{y} {leave}");

        public void MouseClick(int x, int y, int button, bool mouseUp, int clickCount) => events.Add($"click {x},{y} {button} {mouseUp} {clickCount}");

        public void MouseWheel(int x, int y, int deltaX, int deltaY) => events.Add($"wheel {x},{y} {deltaX},{deltaY}");

        public void Dispose() => Disposed = true;
    }
}
