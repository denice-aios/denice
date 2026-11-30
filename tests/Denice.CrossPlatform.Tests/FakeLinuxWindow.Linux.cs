// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.Desktop.Browser;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>An X11 window with no X server: a fixed drawable and size, and whether it was released.</summary>
internal sealed class FakeLinuxWindow : ILinuxWindow
{
    /// <summary>Initializes a new instance of the <see cref="FakeLinuxWindow"/> class.</summary>
    /// <param name="visual">The X11 visual the window was created with.</param>
    internal FakeLinuxWindow(int visual)
    {
        Visual = visual;
    }

    /// <inheritdoc />
    public nuint Handle => 0x42;

    /// <inheritdoc />
    public SKSizeI Size { get; set; } = new(64, 48);

    /// <inheritdoc />
    public bool CloseRequested => false;

    /// <summary>Gets the X11 visual the window was created with.</summary>
    internal int Visual { get; }

    /// <summary>Gets a value indicating whether the window was released.</summary>
    internal bool Disposed { get; private set; }

    /// <summary>Gets the titles shown, in order.</summary>
    internal List<string> Titles { get; } = [];

    /// <inheritdoc />
    public void AttachBrowser(IPlatformBrowser browser)
    {
    }

    /// <inheritdoc />
    public void Pump()
    {
    }

    /// <inheritdoc />
    public void ShowTitle(string title) => Titles.Add(title);

    /// <inheritdoc />
    public void Dispose() => Disposed = true;
}
