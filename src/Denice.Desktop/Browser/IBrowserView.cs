// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>The live CEF browser, as the browser's state machine drives it; released when CEF closes it.</summary>
internal interface IBrowserView : IDisposable
{
    /// <summary>Loads a document in the main frame.</summary>
    /// <param name="url">The absolute document URL.</param>
    void LoadUrl(string url);

    /// <summary>Tells CEF the viewport changed; CEF reads the new size back from the state.</summary>
    void WasResized();

    /// <summary>
    /// Asks Chromium for its next frame: the page's animations and requestAnimationFrame advance one step and a changed
    /// picture is painted. Chromium draws no frame it was not asked for (external begin frames).
    /// </summary>
    void BeginFrame();

    /// <summary>Begins closing the browser, forcing it closed.</summary>
    void Close();

    /// <summary>Delivers a pointer movement.</summary>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="leave">Whether the pointer left the viewport.</param>
    void MouseMove(int x, int y, bool leave);

    /// <summary>Delivers a mouse button. Buttons are left=0, middle=1, right=2.</summary>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="button">The mouse button number.</param>
    /// <param name="mouseUp">Whether this releases the button.</param>
    /// <param name="clickCount">The number of clicks.</param>
    void MouseClick(int x, int y, int button, bool mouseUp, int clickCount);

    /// <summary>Delivers wheel deltas.</summary>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="deltaX">The horizontal wheel delta.</param>
    /// <param name="deltaY">The vertical wheel delta.</param>
    void MouseWheel(int x, int y, int deltaX, int deltaY);
}
