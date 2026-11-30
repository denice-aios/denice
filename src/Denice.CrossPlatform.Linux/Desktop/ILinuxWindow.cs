// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Browser;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// The X11 window the GPU context presents into: its drawable, size and close request, pumped on the desktop thread.
/// X11 windowing is not GPU code, so it stays in this assembly (<see cref="LinuxWindow"/>); the interface lets the GPU
/// context's logic run against a fake window on any machine.
/// </summary>
internal interface ILinuxWindow : IDisposable
{
    /// <summary>Gets the drawable X11 window identifier.</summary>
    nuint Handle { get; }

    /// <summary>Gets the latest drawable dimensions.</summary>
    SKSizeI Size { get; }

    /// <summary>Gets a value indicating whether the owner should begin ordered shutdown.</summary>
    bool CloseRequested { get; }

    /// <summary>Attaches the browser owned by the desktop lifetime.</summary>
    /// <param name="browser">The borrowed browser.</param>
    void AttachBrowser(IPlatformBrowser browser);

    /// <summary>Processes pending X11 events without blocking the CEF pump.</summary>
    void Pump();

    /// <summary>Shows a title, such as the recording's failure, in the window title bar.</summary>
    /// <param name="title">The title to display.</param>
    void ShowTitle(string title);
}
