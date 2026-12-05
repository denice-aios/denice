// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>A browser whose load results come from a <see cref="RecoveryScript"/>.</summary>
internal sealed class ScriptedRecoveryBrowser : IPlatformBrowser
{
    private readonly RecoveryScript script;

    private ScriptedRecoveryBrowser(RecoveryScript script)
    {
        this.script = script;
    }

    public bool IsClosed => false;

    public bool IsReady => script.Ready;

    public string? LastLoadError => script.LoadError;

    public SKRect? OrbSlot => null;

    public bool? ReducedMotion => null;

    /// <summary>Creates the browser.</summary>
    /// <param name="script">The script its load results come from.</param>
    /// <returns>The browser.</returns>
    public static IPlatformBrowser Create(RecoveryScript script) => new ScriptedRecoveryBrowser(script ?? throw new ArgumentNullException(nameof(script)));

    public void Navigate(Uri url)
    {
        script.Navigations.Add(url);
        script.Ready = false;
        script.LoadError = null;
    }

    public void Start(Uri url, int width, int height, IPlatformBrowserFrameSink frames, IPlatformBrowserAudioSink audio, string cachePath, int debugPort) => throw new NotSupportedException();

    public void Pump()
    {
        // Nothing to pump.
    }

    public void BeginFrame()
    {
        // Not used by the follower.
    }

    public void Resize(int width, int height)
    {
        // Not used by the follower.
    }

    public void RequestClose()
    {
        // Not used by the follower.
    }

    public void Shutdown()
    {
        // Not used by the follower.
    }

    public void MouseMove(int x, int y, bool leave)
    {
        // Not used by the follower.
    }

    public void MouseClick(int x, int y, int button, bool mouseUp, int clickCount)
    {
        // Not used by the follower.
    }

    public void MouseWheel(int x, int y, int deltaX, int deltaY)
    {
        // Not used by the follower.
    }
}
