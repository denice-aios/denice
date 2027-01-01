// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Scripts a browser with no engine for the desktop run: it records its start, the input and pumps it receives, and its
/// close and shutdown in <see cref="Events"/>, and closes after a scripted number of pumps once a close is requested. The
/// browser itself (<see cref="ScriptedDesktopBrowser"/>) is reached only as its interface.
/// </summary>
public sealed class DesktopBrowserScript
{
    private int _pumpsUntilClosed = -1;

    /// <summary>Gets a value indicating whether no browser is open: before its start, and once it has closed.</summary>
    internal bool IsClosed { get; private set; } = true;

    /// <summary>Gets the pumps received.</summary>
    internal int Pumps { get; private set; }

    /// <summary>Gets a value indicating whether a close was requested.</summary>
    internal bool CloseRequested { get; private set; }

    /// <summary>Gets or sets the pumps after a close request at which the browser closes; never when unset.</summary>
    internal int? ClosesAfterPumps { get; set; }

    /// <summary>Gets the mouse input received, as text.</summary>
    internal List<string> Input { get; } = [];

    /// <summary>Gets or sets the log the browser's start, close request and shutdown are written to, in order.</summary>
    internal List<string> Events { get; set; } = [];

    /// <summary>Gets the viewport, in points, the browser was started with.</summary>
    internal SKSizeI StartViewport { get; private set; }

    /// <summary>Gets each viewport, in points, the browser was resized to, in order.</summary>
    internal List<SKSizeI> Viewports { get; } = [];

    /// <summary>Gets the frames the run asked the browser for.</summary>
    internal int BeginFrames { get; private set; }

    /// <summary>Gets or sets the orb slot the page reports, if it has reported one.</summary>
    internal SKRect? OrbSlot { get; set; }

    /// <summary>Gets or sets the orb area the page reports with the slot, if it has reported one.</summary>
    internal SKRect? OrbArea { get; set; }

    /// <summary>Gets or sets a value indicating whether the page the browser shows has loaded.</summary>
    internal bool Ready { get; set; }

    /// <summary>Gets or sets what runs on each pump of the browser, after the browser's own work: the host's audio output.</summary>
    internal Action? OnPump { get; set; }

    /// <summary>Gets or sets the failure the browser's start throws, if any.</summary>
    internal Exception? StartFailure { get; set; }

    /// <summary>Creates the scripted browser.</summary>
    /// <returns>The browser, as its interface.</returns>
    internal IPlatformBrowser Browser() => ScriptedDesktopBrowser.Create(this);

    /// <summary>Records one pump; closes the browser once the scripted pumps after a close request have run.</summary>
    /// <summary>Counts a frame the run asked for.</summary>
    internal void BeginFrame() => BeginFrames++;

    internal void Pump()
    {
        Pumps++;
        if (_pumpsUntilClosed > 0 && --_pumpsUntilClosed == 0)
        {
            IsClosed = true;
        }

        OnPump?.Invoke();
    }

    /// <summary>Records a start; the browser then stays open until a close is requested.</summary>
    /// <param name="url">The startup page.</param>
    /// <param name="width">The viewport's width in points.</param>
    /// <param name="height">The viewport's height in points.</param>
    internal void Start(Uri url, int width, int height)
    {
        Events.Add("browser start " + url);
        StartViewport = new SKSizeI(width, height);
        if (StartFailure is { } failure)
        {
            throw failure;
        }

        IsClosed = false;
    }

    /// <summary>Records a close request.</summary>
    internal void RequestClose()
    {
        Events.Add("browser close");
        CloseRequested = true;
        _pumpsUntilClosed = ClosesAfterPumps ?? -1;
    }

    /// <summary>Records CEF shutdown.</summary>
    internal void Shutdown() => Events.Add("browser shutdown");
}
