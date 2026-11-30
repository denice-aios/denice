// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser a <see cref="DesktopBrowserScript"/> scripts. It is a contract implementation, so it is created only through
/// its public factory and handed out as its interface; the factory is public, the way a contract hands out its
/// implementation, so returning the interface is its public surface.
/// </summary>
public sealed class ScriptedDesktopBrowser : IPlatformBrowser
{
    private readonly DesktopBrowserScript _script;

    private ScriptedDesktopBrowser(DesktopBrowserScript script) => _script = script;

    public bool IsClosed => _script.IsClosed;

    public bool IsReady => false;

    public string? LastLoadError => null;

    /// <summary>Creates a browser over a script.</summary>
    /// <param name="script">The script.</param>
    /// <returns>The browser, as its interface.</returns>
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
