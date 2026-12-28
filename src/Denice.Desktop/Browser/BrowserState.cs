// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using SkiaSharp;

namespace Denice.Desktop.Browser;

/// <summary>
/// The browser's state and the rules CEF's callbacks apply to it, apart from the CEF handler shells that only translate
/// each callback into one call here (<see cref="CefChromiumRuntime"/>): the live browser, the viewport, the current
/// navigation's readiness and failure, the orb slot, the orb area and the motion preference the page reports, the popup layer, and the first failure a native
/// callback contained for the main thread.
/// </summary>
internal sealed class BrowserState
{
    private const string OrbReport = "denice:orb ";
    private const string ScreenReport = "denice:screen ";
    private readonly Queue<string> _answers = new();
    private int _popupX;
    private int _popupY;
    private int _popupWidth;
    private int _popupHeight;
    private bool _popupVisible;

    /// <summary>Gets or sets the live browser, or null before CEF created it and after it closed.</summary>
    internal BrowserHandle? Browser { get; set; }

    /// <summary>Gets or sets a value indicating whether close was requested; frames are no longer forwarded after it.</summary>
    internal bool Closing { get; set; }

    /// <summary>
    /// Gets how many paints CEF has delivered, CPU or GPU, including those that arrive while the browser closes: each is
    /// the end of a readback Chromium had in flight.
    /// </summary>
    internal int Paints { get; private set; }

    /// <summary>Gets or sets the viewport width.</summary>
    internal int Width { get; set; }

    /// <summary>Gets or sets the viewport height.</summary>
    internal int Height { get; set; }

    /// <summary>Gets or sets a callback failure for the main loop.</summary>
    internal string? Failure { get; set; }

    /// <summary>Gets or sets a value indicating whether the current main-document navigation loaded.</summary>
    internal bool Ready { get; set; }

    /// <summary>Gets or sets the failure of the current main-document navigation.</summary>
    internal string? LoadError { get; set; }

    /// <summary>Gets the orb's slot the main page last reported, in page points; null before its first report.</summary>
    internal SKRect? OrbSlot { get; private set; }

    /// <summary>Gets the layout's orb area the main page last reported with the slot, in page points; null before its first report.</summary>
    internal SKRect? OrbArea { get; private set; }

    /// <summary>Gets or sets the main-document URL most recently requested through Navigate or Start.</summary>
    internal Uri? Requested { get; set; }

    /// <summary>Gets or sets a value indicating whether the requested navigation has not started loading yet.</summary>
    internal bool Pending { get; set; }

    /// <summary>
    /// Gets the application-page revision whose screen connection the page reported established and not yet closed, or 0.
    /// </summary>
    internal long ScreenRevision { get; private set; }

    /// <summary>Gets how many screen connections the pages reported established: each one a new connection.</summary>
    internal int ScreenConnections { get; private set; }

    /// <summary>Gets the application-page revision whose screen connection closed after it was established, or 0.</summary>
    internal long ScreenLost { get; private set; }

    /// <summary>
    /// Gets how many main documents the browser has begun or lost: each main-frame load start and each end of the page's
    /// process is a new count, so a page's objects belong to the count they were made under.
    /// </summary>
    internal int Documents { get; private set; }

    /// <summary>Gets or sets the clock timestamp probe lines count from (probe).</summary>
    internal long ProbeZero { get; set; }

    /// <summary>Writes one probe line, with the milliseconds since the browser started (probe).</summary>
    /// <param name="text">The line.</param>
    internal void ProbeLine(string text)
    {
        long ms = (long)ServiceLookup.Get<TimeProvider>().GetElapsedTime(ProbeZero).TotalMilliseconds;
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"probe {text} browser-ms={ms}"));
    }

    /// <summary>Whether a main-frame load result belongs to the requested navigation; fragments are ignored.</summary>
    /// <param name="url">The frame URL CEF reported.</param>
    /// <returns>Whether it is the current navigation.</returns>
    internal bool IsCurrent(string url) =>
        Requested is { } requested
        && string.Equals(WithoutFragment(url), WithoutFragment(requested.AbsoluteUri), StringComparison.Ordinal);

    /// <summary>Requests a new main-document navigation: it is pending, not ready and has no failure yet.</summary>
    /// <param name="url">The requested document.</param>
    internal void Request(Uri url)
    {
        Requested = url;
        Pending = true;
        Ready = false;
        LoadError = null;
        LeftScreen();
    }

    /// <summary>A load started; every main-document load that starts is the current navigation, whether DENICE or the page started it.</summary>
    /// <param name="isMain">Whether the frame is the main frame.</param>
    internal void OnLoadStart(bool isMain)
    {
        if (isMain)
        {
            Pending = false;
            Ready = false;
            Documents++;
        }
    }

    /// <summary>
    /// A load ended. A load that ends before the requested one has started belongs to the previous document. A load
    /// failure is not fatal: the desktop follows it with the application session. A bundled data URL loads with status zero.
    /// </summary>
    /// <param name="isMain">Whether the frame is the main frame.</param>
    /// <param name="url">The frame's URL.</param>
    /// <param name="httpStatusCode">The HTTP status, zero for a data URL.</param>
    internal void OnLoadEnd(bool isMain, string url, int httpStatusCode)
    {
        if (!isMain || Pending)
        {
            return;
        }

        bool bundled = url.StartsWith("data:", StringComparison.Ordinal);
        Ready = httpStatusCode is >= 200 and < 400 || (bundled && httpStatusCode == 0);
        LoadError = Ready ? null : LoadError ?? string.Create(CultureInfo.InvariantCulture, $"The application page returned HTTP {httpStatusCode}.");
    }

    /// <summary>
    /// A load failed. A superseded navigation reports Aborted. Before the requested load starts, only its own failure counts.
    /// </summary>
    /// <param name="isMain">Whether the frame is the main frame.</param>
    /// <param name="aborted">Whether CEF reported the load as aborted.</param>
    /// <param name="errorText">CEF's error text.</param>
    /// <param name="errorCode">CEF's error code.</param>
    /// <param name="failedUrl">The URL that failed.</param>
    internal void OnLoadError(bool isMain, bool aborted, string errorText, int errorCode, string failedUrl)
    {
        if (isMain && !aborted && (!Pending || IsCurrent(failedUrl)))
        {
            Pending = false;
            Ready = false;
            LoadError = string.Create(CultureInfo.InvariantCulture, $"The application page could not load: {errorText} ({errorCode}).");
        }
    }

    /// <summary>
    /// The page's own process ended (it runs outside DENICE, started by CEF from the browser helper): the page is no
    /// longer loaded, and its end is the current navigation's failure, which the desktop follows as any load failure (the
    /// startup page shows it, then the application page is loaded again). DENICE itself runs on.
    /// </summary>
    /// <param name="status">How the process ended, as CEF names it.</param>
    /// <param name="exitCode">The process's exit code.</param>
    /// <param name="errorText">CEF's description of the end.</param>
    internal void OnPageProcessEnded(string status, int exitCode, string errorText)
    {
        Pending = false;
        Ready = false;
        Documents++;
        LeftScreen();
        LoadError = string.Create(CultureInfo.InvariantCulture, $"The page's process ended: {status}, exit code {exitCode} ({errorText}).");
    }

    /// <summary>
    /// Reads one console message of the main page: the screen reports the orb's slot and the layout's orb area it sits in as
    /// "denice:orb x y size areaX areaY areaWidth areaHeight", in page points, and its screen connection as
    /// "denice:screen revision connected" once the core has welcomed it and "denice:screen revision closed" when it closes,
    /// with the application-page revision its address carries; a page answers a question Denice asked it
    /// (<see cref="PageQuestions"/>) as "denice:answer ...", kept until taken. A report the host acts on is consumed; any
    /// other message is left to Chromium's log.
    /// </summary>
    /// <param name="message">The console message.</param>
    /// <returns><see langword="true"/> when the message was a valid orb or screen report, or an answer.</returns>
    internal bool OnConsoleMessage(string message)
    {
        if (message is null)
        {
            return false;
        }

        if (message.StartsWith(PageQuestions.Answer, StringComparison.Ordinal))
        {
            _answers.Enqueue(message[PageQuestions.Answer.Length..]);
            return true;
        }

        if (message.StartsWith(ScreenReport, StringComparison.Ordinal))
        {
            return OnScreenReport(message[ScreenReport.Length..]);
        }

        if (!message.StartsWith(OrbReport, StringComparison.Ordinal))
        {
            return false;
        }

        string[] parts = message[OrbReport.Length..].Split(' ');
        var numbers = new double[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) || !double.IsFinite(numbers[i]))
            {
                return false;
            }
        }

        if (numbers is not [double x, double y, double size, double areaX, double areaY, double areaWidth, double areaHeight] || size < 0 || areaWidth < 0 || areaHeight < 0)
        {
            return false;
        }

        OrbSlot = SKRect.Create((float)x, (float)y, (float)size, (float)size);
        OrbArea = SKRect.Create((float)areaX, (float)areaY, (float)areaWidth, (float)areaHeight);
        return true;
    }

    /// <summary>Takes the page's oldest answer not yet taken.</summary>
    /// <param name="answer">The answer, without its prefix.</param>
    /// <returns>Whether there was one.</returns>
    internal bool TakeAnswer([NotNullWhen(true)] out string? answer) => _answers.TryDequeue(out answer);

    /// <summary>CEF created a browser: it is the live one.</summary>
    /// <param name="browser">The created browser.</param>
    internal void OnAfterCreated(BrowserHandle browser) => Browser = browser;

    /// <summary>CEF is about to close the browser: it is released and the browser is closed, its page's screen connection with it.</summary>
    internal void OnBeforeClose()
    {
        if (Browser is { } closed)
        {
            ServiceLookup.Get<IBrowserView>().Release(closed);
        }

        Browser = null;
        LeftScreen();
    }

    /// <summary>CEF delivered a paint, CPU or GPU: one readback Chromium had in flight has finished.</summary>
    internal void OnPaint() => Paints++;

    /// <summary>CEF painted CPU pixels, which DENICE never accepts.</summary>
    internal void OnCpuPaint()
    {
        OnPaint();
        Failure = "CEF produced CPU pixels instead of the required GPU buffer.";
    }

    /// <summary>Shows or hides the popup layer at its last size.</summary>
    /// <param name="sink">The frame sink.</param>
    /// <param name="show">Whether the popup is visible.</param>
    internal void OnPopupShow(IPlatformBrowserFrameSink sink, bool show)
    {
        _popupVisible = show;
        Contain(() => sink.OnPopup(show, _popupX, _popupY, _popupWidth, _popupHeight));
    }

    /// <summary>Hides the popup layer if it is shown: the browser that showed it is being replaced.</summary>
    /// <param name="sink">The frame sink.</param>
    internal void HidePopup(IPlatformBrowserFrameSink sink)
    {
        if (_popupVisible)
        {
            OnPopupShow(sink, false);
        }
    }

    /// <summary>Moves or resizes the popup layer, keeping its visibility.</summary>
    /// <param name="sink">The frame sink.</param>
    /// <param name="x">The horizontal coordinate.</param>
    /// <param name="y">The vertical coordinate.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    internal void OnPopupSize(IPlatformBrowserFrameSink sink, int x, int y, int width, int height)
    {
        (_popupX, _popupY, _popupWidth, _popupHeight) = (x, y, width, height);
        Contain(() => sink.OnPopup(_popupVisible, x, y, width, height));
    }

    /// <summary>Contains a managed callback's exception at the native boundary, keeping it for the main loop.</summary>
    /// <param name="callback">The synchronous managed callback.</param>
    internal void Contain(Action callback) => Contain(static action => action(), callback);

    /// <summary>
    /// Contains a managed callback's exception at the native boundary, keeping it for the main loop: the callback is static and
    /// is handed its argument, so no closure is made for it.
    /// </summary>
    /// <typeparam name="T">The callback's argument.</typeparam>
    /// <param name="callback">The synchronous managed callback.</param>
    /// <param name="argument">Its argument.</param>
    internal void Contain<T>(Action<T> callback, T argument)
    {
        ArgumentNullException.ThrowIfNull(callback);
        try
        {
            callback(argument);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Failure = error.ToString();
        }
    }

    /// <summary>
    /// Contains a managed call's exception at the native boundary, keeping it for the main loop: the call carries its own
    /// arguments (<see cref="IContainedCall"/>), so no closure is made for them: for the browser audio's per-packet calls.
    /// </summary>
    /// <typeparam name="TCall">The call's type.</typeparam>
    /// <param name="call">The synchronous managed call.</param>
    internal void Contain<TCall>(in TCall call)
        where TCall : IContainedCall, allows ref struct
    {
        try
        {
            call.Run();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Failure = error.ToString();
        }
    }

    /// <summary>Takes the failure kept for the main loop, once.</summary>
    /// <returns>The failure, or null.</returns>
    internal string? TakeFailure()
    {
        string? failure = Failure;
        Failure = null;
        return failure;
    }

    private static string WithoutFragment(string url) => url.IndexOf('#', StringComparison.Ordinal) is var hash and >= 0 ? url[..hash] : url;

    // The page's screen connection report: "<revision> connected" or "<revision> closed", the revision greater than zero.
    private bool OnScreenReport(string report)
    {
        string[] parts = report.Split(' ');
        if (parts.Length != 2
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long revision)
            || revision <= 0)
        {
            return false;
        }

        switch (parts[1])
        {
            case "connected":
                ScreenRevision = revision;
                ScreenConnections++;
                ScreenLost = 0;
                return true;
            case "closed":
                if (ScreenRevision == revision)
                {
                    ScreenRevision = 0;
                    ScreenLost = revision;
                }

                return true;
            default:
                return false;
        }
    }

    // The page left: its screen connection goes with it, and is not a connection lost after it was made.
    private void LeftScreen()
    {
        ScreenRevision = 0;
        ScreenLost = 0;
    }
}
