// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Scripts a browser with no engine for the desktop's frame loop: it records the input and pumps it receives and closes
/// after a scripted number of pumps once a close is requested. The browser itself is reached only as its interface.
/// </summary>
internal sealed class DesktopBrowserScript
{
    private int _pumpsUntilClosed = -1;

    /// <summary>Gets a value indicating whether the browser has closed.</summary>
    internal bool IsClosed { get; private set; }

    /// <summary>Gets the pumps received.</summary>
    internal int Pumps { get; private set; }

    /// <summary>Gets a value indicating whether a close was requested.</summary>
    internal bool CloseRequested { get; private set; }

    /// <summary>Gets or sets the pumps after a close request at which the browser closes; never when unset.</summary>
    internal int? ClosesAfterPumps { get; set; }

    /// <summary>Gets the mouse input received, as text.</summary>
    internal List<string> Input { get; } = [];

    /// <summary>Creates the scripted browser.</summary>
    /// <returns>The browser, as its interface.</returns>
    internal IPlatformBrowser Browser() => ScriptedDesktopBrowser.Create(this);

    private void Pump()
    {
        Pumps++;
        if (_pumpsUntilClosed > 0 && --_pumpsUntilClosed == 0)
        {
            IsClosed = true;
        }
    }

    private void RequestClose()
    {
        CloseRequested = true;
        _pumpsUntilClosed = ClosesAfterPumps ?? -1;
    }

    private sealed class ScriptedDesktopBrowser : IPlatformBrowser
    {
        private readonly DesktopBrowserScript _script;

        private ScriptedDesktopBrowser(DesktopBrowserScript script) => _script = script;

        public bool IsClosed => _script.IsClosed;

        public bool IsReady => false;

        public string? LastLoadError => null;

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "Contract factories return their interface under the project ownership rules.")]
        public static IPlatformBrowser Create(DesktopBrowserScript script) => new ScriptedDesktopBrowser(script);

        public void Start(Uri url, int width, int height, IPlatformBrowserFrameSink frames, IPlatformBrowserAudioSink audio, string cachePath, int debugPort) => throw new NotSupportedException();

        public void Pump() => _script.Pump();

        public void Navigate(Uri url)
        {
        }

        public void Resize(int width, int height)
        {
        }

        public void RequestClose() => _script.RequestClose();

        public void Shutdown()
        {
        }

        public void MouseMove(int x, int y, bool leave) => _script.Input.Add($"move {x},{y}");

        public void MouseClick(int x, int y, int button, bool mouseUp, int clickCount) => _script.Input.Add($"click {x},{y} button {button} {(mouseUp ? "up" : "down")} x{clickCount}");

        public void MouseWheel(int x, int y, int deltaX, int deltaY) => _script.Input.Add($"wheel {x},{y}");
    }
}
