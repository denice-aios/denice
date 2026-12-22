// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// What the browser's state machine does to the live CEF browser it holds (<see cref="BrowserHandle"/>); the browser is
/// released when CEF closes it.
/// </summary>
internal interface IBrowserView
{
    /// <summary>Loads a document in the main frame.</summary>
    /// <param name="browser">The live browser.</param>
    /// <param name="url">The absolute document URL.</param>
    void LoadUrl(BrowserHandle browser, string url);

    /// <summary>Tells CEF the viewport changed; CEF reads the new size back from the state.</summary>
    /// <param name="browser">The live browser.</param>
    void WasResized(BrowserHandle browser);

    /// <summary>
    /// Asks Chromium for its next frame: the page's animations and requestAnimationFrame advance one step and a changed
    /// picture is painted. Chromium draws no frame it was not asked for (external begin frames).
    /// </summary>
    /// <param name="browser">The live browser.</param>
    void BeginFrame(BrowserHandle browser);

    /// <summary>Hides the browser, so its frames stop being captured, and begins closing it, forcing it closed.</summary>
    /// <param name="browser">The live browser.</param>
    void Close(BrowserHandle browser);

    /// <summary>Delivers a pointer movement.</summary>
    /// <param name="browser">The live browser.</param>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="leave">Whether the pointer left the viewport.</param>
    void MouseMove(BrowserHandle browser, int x, int y, bool leave);

    /// <summary>Delivers a mouse button. Buttons are left=0, middle=1, right=2.</summary>
    /// <param name="browser">The live browser.</param>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="button">The mouse button number.</param>
    /// <param name="mouseUp">Whether this releases the button.</param>
    /// <param name="clickCount">The number of clicks.</param>
    void MouseClick(BrowserHandle browser, int x, int y, int button, bool mouseUp, int clickCount);

    /// <summary>Delivers wheel deltas.</summary>
    /// <param name="browser">The live browser.</param>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="deltaX">The horizontal wheel delta.</param>
    /// <param name="deltaY">The vertical wheel delta.</param>
    void MouseWheel(BrowserHandle browser, int x, int y, int deltaX, int deltaY);

    /// <summary>Runs a script in the main frame, such as a question Denice asks the page (<see cref="PageQuestions"/>).</summary>
    /// <param name="browser">The live browser.</param>
    /// <param name="script">The script.</param>
    void RunScript(BrowserHandle browser, string script);

    /// <summary>
    /// Evaluates an expression in the page's main frame through the DevTools protocol, in process, with no remote-debugging
    /// session: <c>Runtime.evaluate</c> as a user gesture, awaiting a promise it returns and answering by value. Its result
    /// arrives at the browser's DevTools observer (<see cref="ObserveDevTools"/>) under the returned identifier. On the
    /// browser's thread.
    /// </summary>
    /// <param name="browser">The live browser.</param>
    /// <param name="expression">The expression.</param>
    /// <returns>The call's identifier, or 0 when DevTools did not accept it.</returns>
    int Evaluate(BrowserHandle browser, string expression);

    /// <summary>Observes the results of the browser's DevTools method calls until the returned registration is disposed.</summary>
    /// <param name="browser">The live browser.</param>
    /// <param name="answered">Receives each result on the browser's thread: the call's identifier, whether it succeeded,
    /// and its JSON result (or its JSON error).</param>
    /// <returns>The registration; disposing it ends the observation.</returns>
    IDisposable ObserveDevTools(BrowserHandle browser, Action<int, bool, string> answered);

    /// <summary>Releases the browser wrapper once CEF has closed the browser.</summary>
    /// <param name="browser">The closed browser.</param>
    void Release(BrowserHandle browser);
}
