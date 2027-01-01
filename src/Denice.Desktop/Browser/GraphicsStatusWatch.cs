// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// When the web engine's graphics are Up: only once the page is actually drawing (Tim, 2026-12-07: "WE need to report
/// staatus not apsweration.  SO we need to report down until we are ACTUALLY doing the job and up (as best as our tooling
/// can support)."; decided 2026-12-06: back = app page loaded and pictures flowing again for 1 s). Down is reported by the
/// <see cref="GraphicsProcessReporter"/> as the graphics process ends. Up needs a graphics process that announced itself
/// and is still running, the browser not being replaced, its page loaded, a picture from that process, and the page's
/// animation frames answering without a break longer than <see cref="Gap"/> for <see cref="Flowing"/>. Its frames are
/// asked one at a time (<see cref="PageQuestions.Frame"/>): a frame runs only when the graphics process answered the one
/// before, so they stop as soon as pictures do. After an Up that follows a Down, the page is checked (<see cref="PageCheck"/>).
/// The same frames and the same check give the application page's readiness (<see cref="ApplicationPageWatch"/>): the page of the
/// requested revision loaded, its own screen connection present, a second of fresh frames counted from that page and
/// connection (the window starts again whenever the browser, revision or connection changes), the graphics Up when their
/// process is announced, then its check, one at a time; a check whose page, revision, browser or connection changes is
/// cancelled. Played by the browser's thread in its pump. One per browser.
/// </summary>
internal sealed class GraphicsStatusWatch
{
    /// <summary>How long the page's frames must keep answering before Up.</summary>
    internal static readonly TimeSpan Flowing = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait for a frame's answer that still counts as the frames flowing; a frame is asked again after it.</summary>
    internal static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(250);

    private readonly PageCheck _check = new();
    private bool _up;
    private bool _recovering;
    private int _losses;
    private int _process;
    private int _paintsAtProcess;
    private int _question;
    private int _answered;
    private long _askedAt;
    private long _lastAnswer;
    private long? _since;
    private PageKey _page = new(null, 0, 0);
    private int _pageFrom;
    private long? _pageSince;
    private PageKey? _checked;
    private Action? _cancelCheck;
    private Task? _checkAnswered;
    private long? _freshFor;
    private int _freshFrom;
    private int _freshPaints;
    private long? _freshSince;

    /// <summary>One pump: takes the page's answers, asks its next frame, and reports Up once its frames have flowed.</summary>
    /// <param name="state">The browser's state.</param>
    /// <param name="replacing">Whether the browser is being replaced after a graphics loss.</param>
    /// <param name="pointer">Where the pointer is on the page, for the page check.</param>
    internal void Tick(BrowserState state, bool replacing, PagePoint pointer)
    {
        GraphicsProcessReporter reporter = ServiceLookup.Get<GraphicsProcessReporter>();
        long now = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        if (reporter.Losses != _losses)
        {
            _losses = reporter.Losses;
            _up = false;
            _recovering = true;
            _since = null;
            StopCheck();
            ServiceLookup.Get<ApplicationPageWatch>().Lost();
        }

        BrowserHandle? browser = replacing || !state.Ready ? null : state.Browser;
        Follow(PageKey.Of(state, browser));
        TakeAnswers(state, browser, pointer, now);
        ReportPage(state);

        // The process is read once a pass: one announced later in the pass is the next pass's, after its loss is seen.
        int process = reporter.Current;
        bool graphicsAsk = !_up && Watch(state, browser, process, now);
        bool freshAsk = _up && Freshen(state, browser, reporter, process, now);
        bool graphicsOk = _up || reporter.Announcements == 0;
        TakeCheck(now);
        bool pageAsk = PursuePage(browser, graphicsOk, now);
        if ((graphicsAsk || pageAsk || freshAsk) && browser is not null && (_question == _answered || ServiceLookup.Get<TimeProvider>().GetElapsedTime(_askedAt, now) > Gap))
        {
            _question++;
            _askedAt = now;
            ServiceLookup.Get<IBrowserView>().RunScript(browser, PageQuestions.Frame(_question));
        }
    }

    // webengine.page Down for the requested application page whose screen connection closed after it was made; its failed
    // load or ended renderer is the page follower's to report, as it falls back.
    private static void ReportPage(BrowserState state)
    {
        long requested = ApplicationPageRevision.In(state.Requested);
        if (requested != 0 && state.ScreenLost == requested)
        {
            ServiceLookup.Get<ApplicationPageWatch>().Down(string.Create(CultureInfo.InvariantCulture, $"the screen connection of page revision {requested} closed"));
        }
    }

    // A new page, browser or connection: its fresh frames are counted from now, a check of the one before is cancelled, and
    // the readiness of the one before ends.
    private void Follow(PageKey page)
    {
        if (page == _page)
        {
            return;
        }

        _page = page;
        _pageSince = null;
        _pageFrom = _question;
        StopCheck();
        ServiceLookup.Get<ApplicationPageWatch>().Changed(page.Revision);
    }

    // The page's answers: each frame's goes to the flow, the rest to the page check while the page is live.
    private void TakeAnswers(BrowserState state, BrowserHandle? browser, PagePoint pointer, long now)
    {
        while (state.TakeAnswer(out string? answer))
        {
            if (answer.StartsWith(PageQuestions.FrameAnswered, StringComparison.Ordinal)
                && int.TryParse(answer.AsSpan(PageQuestions.FrameAnswered.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            {
                Answered(number, now);
            }
            else if (browser is not null)
            {
                _check.Answered(answer, browser, pointer);
            }
        }
    }

    // While not Up: Up once the frames have flowed for long enough, from the first answer to the latest, with a picture
    // from the current process; otherwise the page's next frame is wanted.
    private bool Watch(BrowserState state, BrowserHandle? browser, int process, long now)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();

        // A picture counts from the moment its process is seen, whichever browser draws it.
        if (process != _process)
        {
            _process = process;
            _paintsAtProcess = state.Paints;
            _since = null;
        }

        if (process == 0 || browser is null || (_since is not null && clock.GetElapsedTime(_lastAnswer, now) > Gap))
        {
            _since = null;
        }

        if (process == 0 || browser is null)
        {
            return false;
        }

        if (_since is { } since && clock.GetElapsedTime(since, _lastAnswer) >= Flowing && state.Paints > _paintsAtProcess)
        {
            _up = true;
            ServiceLookup.Get<GraphicsProcessReporter>().Drew(process, now);
            ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Up, string.Create(CultureInfo.InvariantCulture, $"gpu process {process} drawing the page for {Flowing.TotalSeconds:0} s"));
            if (_recovering)
            {
                _recovering = false;
                StartCheck(browser);
            }

            return false;
        }

        return true;
    }

    // While Up and a fresh drawing is wanted (a new attempt of the start), the page's frames are asked again: once frames
    // asked after the want have flowed for Flowing, with a picture from the current process since, the drawing is reported
    // afresh. Nothing is forced down for it; a gap over Gap starts its window again.
    private bool Freshen(BrowserState state, BrowserHandle? browser, GraphicsProcessReporter reporter, int process, long now)
    {
        if (reporter.FreshWantedAfter is not { } after || browser is null || process == 0)
        {
            _freshFor = null;
            return false;
        }

        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        if (_freshFor != after)
        {
            _freshFor = after;
            _freshFrom = _question;
            _freshPaints = state.Paints;
            _freshSince = null;
        }

        if (_freshSince is not null && clock.GetElapsedTime(_lastAnswer, now) > Gap)
        {
            _freshSince = null;
            _freshFrom = _question;
        }

        if (_freshSince is { } since && clock.GetElapsedTime(since, _lastAnswer) >= Flowing && state.Paints > _freshPaints)
        {
            reporter.Drew(process, now);
            _freshFor = null;
            return false;
        }

        return true;
    }

    // The application page's readiness: wanted for a requested revision's loaded page with its own connection; frames are
    // wanted until they have flowed for a second from that page and connection, then its check runs once the graphics are
    // Up. Notes what the page still needs.
    private bool PursuePage(BrowserHandle? browser, bool graphicsOk, long now)
    {
        if (_page.Revision == 0)
        {
            ServiceLookup.Get<ApplicationPageWatch>().Needs("an application page shown");
            return false;
        }

        string revision = string.Create(CultureInfo.InvariantCulture, $"page revision {_page.Revision}");
        if (ServiceLookup.Get<ApplicationPageWatch>().IsReady)
        {
            // A ready page is checked again where it stands when a fresh observation of it is wanted (a new attempt of the
            // start); its readiness then carries the later check's moment.
            if (browser is not null && graphicsOk && _checkAnswered is null && ServiceLookup.Get<ApplicationPageWatch>().FreshWanted)
            {
                StartCheck(browser);
            }

            return false;
        }

        if (browser is null)
        {
            ServiceLookup.Get<ApplicationPageWatch>().Needs($"{revision} loaded");
            return false;
        }

        if (_page.Connection == 0)
        {
            ServiceLookup.Get<ApplicationPageWatch>().Needs($"the screen connection of {revision}");
            return false;
        }

        if (_pageSince is not null && ServiceLookup.Get<TimeProvider>().GetElapsedTime(_lastAnswer, now) > Gap)
        {
            _pageSince = null;
        }

        if (_pageSince is not { } since || ServiceLookup.Get<TimeProvider>().GetElapsedTime(since, _lastAnswer) < Flowing)
        {
            ServiceLookup.Get<ApplicationPageWatch>().Needs(string.Create(CultureInfo.InvariantCulture, $"{Flowing.TotalSeconds:0} s of fresh frames on {revision}, no gap over {Gap.TotalMilliseconds:0} ms"));
            return true;
        }

        if (!graphicsOk)
        {
            ServiceLookup.Get<ApplicationPageWatch>().Needs("the web engine's graphics Up");
            return false;
        }

        if (_checkAnswered is null)
        {
            StartCheck(browser);
        }

        ServiceLookup.Get<ApplicationPageWatch>().Needs($"the input-check reply of {revision}");
        return false;
    }

    // Starts the page check of the page now shown; one at a time.
    private void StartCheck(BrowserHandle browser)
    {
        StopCheck();
        _checked = _page;
        _ = RunCheckAsync(browser, _page.Revision);
    }

    // Runs one check with its own stop, which the page's loss cancels on this thread (StopCheck) and which is let go once
    // the check has ended. Everything before its wait runs on the caller's thread.
    private async Task RunCheckAsync(BrowserHandle browser, long revision)
    {
        using var stop = new CancellationTokenSource();
        _cancelCheck = stop.Cancel;
        Task answered = _check.CheckAsync(browser, revision, stop.Token);
        _checkAnswered = answered;
        await answered.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    // A check that answered for the page still shown, with its connection, makes that revision ready.
    private void TakeCheck(long now)
    {
        if (_checkAnswered is not { IsCompleted: true } answered)
        {
            return;
        }

        bool ready = answered.IsCompletedSuccessfully && _checked == _page && _page.Revision != 0 && _page.Connection != 0;
        StopCheck();
        if (ready)
        {
            ServiceLookup.Get<ApplicationPageWatch>().Ready(_page.Revision, now);
        }
    }

    // Cancels a check still waiting (the page was lost or changed), and lets go of the one before.
    private void StopCheck()
    {
        if (_checkAnswered is { IsCompleted: false })
        {
            _cancelCheck?.Invoke();
        }

        _cancelCheck = null;
        _checked = null;
        _checkAnswered = null;
    }

    // A frame answered: the flow starts with the first answer and goes on with each later one; the page's own window starts
    // with the first answer to a frame asked of it.
    private void Answered(int number, long now)
    {
        if (number <= _answered)
        {
            return;
        }

        _answered = number;
        _since ??= now;
        if (_freshFor is not null && number > _freshFrom)
        {
            _freshSince ??= now;
        }

        if (number > _pageFrom)
        {
            _pageSince ??= now;
        }

        _lastAnswer = now;
    }

    /// <summary>The page a readiness belongs to: the live browser, the requested revision, and its screen connection.</summary>
    /// <param name="Browser">The live browser with its page loaded, or null.</param>
    /// <param name="Revision">The requested application-page revision; 0 for none.</param>
    /// <param name="Connection">The number of the page's own screen connection; 0 while it has none.</param>
    private sealed record PageKey(BrowserHandle? Browser, long Revision, int Connection)
    {
        // The page now: the connection counts only when it is the requested revision's own.
        internal static PageKey Of(BrowserState state, BrowserHandle? browser)
        {
            long revision = ApplicationPageRevision.In(state.Requested);
            return new PageKey(browser, revision, revision != 0 && state.ScreenRevision == revision ? state.ScreenConnections : 0);
        }
    }
}
