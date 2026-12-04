// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Browser;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser a <see cref="DesktopBrowserScript"/> scripts. It implements the internal browser contract of Denice.Desktop,
/// so it is created only through its factory and handed out as its interface.
/// </summary>
internal sealed class ScriptedDesktopBrowser : IPlatformBrowser
{
    private readonly DesktopBrowserScript _script;

    private ScriptedDesktopBrowser(DesktopBrowserScript script) => _script = script;

    public bool IsClosed => _script.IsClosed;

    public bool IsReady => false;

    public string? LastLoadError => null;

    public SKRect? OrbSlot => _script.OrbSlot;

    public bool? ReducedMotion => _script.ReducedMotion;

    public void Start(Uri url, int width, int height, IPlatformBrowserFrameSink frames, IPlatformBrowserAudioSink audio, string cachePath, int debugPort) => _script.Start(url, width, height, frames);

    public void Pump() => _script.Pump();

    public void BeginFrame() => _script.BeginFrame();

    public void Navigate(Uri url)
    {
    }

    public void Resize(int width, int height) => _script.Viewports.Add(new SKSizeI(width, height));

    public void RequestClose() => _script.RequestClose();

    public void Shutdown() => _script.Shutdown();

    public void MouseMove(int x, int y, bool leave) => _script.Input.Add($"move {x},{y}");

    public void MouseClick(int x, int y, int button, bool mouseUp, int clickCount) => _script.Input.Add($"click {x},{y} button {button} {(mouseUp ? "up" : "down")} x{clickCount}");

    public void MouseWheel(int x, int y, int deltaX, int deltaY) => _script.Input.Add($"wheel {x},{y}");

    /// <summary>Creates a browser over a script.</summary>
    /// <param name="script">The script.</param>
    /// <returns>The browser, as its interface.</returns>
    internal static IPlatformBrowser Create(DesktopBrowserScript script) => new ScriptedDesktopBrowser(script);
}
