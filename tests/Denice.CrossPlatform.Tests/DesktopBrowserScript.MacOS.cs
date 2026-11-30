// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Scripts a browser with no engine for the desktop's frame loop: it records the input and pumps it receives and closes
/// after a scripted number of pumps once a close is requested. The browser itself (<see cref="ScriptedDesktopBrowser"/>) is
/// reached only as its interface.
/// </summary>
public sealed class DesktopBrowserScript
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

    /// <summary>Records one pump; closes the browser once the scripted pumps after a close request have run.</summary>
    internal void Pump()
    {
        Pumps++;
        if (_pumpsUntilClosed > 0 && --_pumpsUntilClosed == 0)
        {
            IsClosed = true;
        }
    }

    /// <summary>Records a close request.</summary>
    internal void RequestClose()
    {
        CloseRequested = true;
        _pumpsUntilClosed = ClosesAfterPumps ?? -1;
    }
}
