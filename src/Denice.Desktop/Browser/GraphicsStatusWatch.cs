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
/// Played by the browser's thread in its pump. One per browser.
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
            _check.Cancel();
        }

        BrowserHandle? browser = replacing || !state.Ready ? null : state.Browser;
        TakeAnswers(state, browser, pointer, now);
        if (!_up)
        {
            Watch(state, browser, reporter.Current, now);
        }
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
    // from the current process; otherwise the page's next frame is asked.
    private void Watch(BrowserState state, BrowserHandle? browser, int process, long now)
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
            return;
        }

        if (_since is { } since && clock.GetElapsedTime(since, _lastAnswer) >= Flowing && state.Paints > _paintsAtProcess)
        {
            _up = true;
            ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Up, string.Create(CultureInfo.InvariantCulture, $"gpu process {process} drawing the page for {Flowing.TotalSeconds:0} s"));
            if (_recovering)
            {
                _recovering = false;
                _check.Start(browser);
            }
        }
        else if (_question == _answered || clock.GetElapsedTime(_askedAt, now) > Gap)
        {
            _question++;
            _askedAt = now;
            ServiceLookup.Get<IBrowserView>().RunScript(browser, PageQuestions.Frame(_question));
        }
    }

    // A frame answered: the flow starts with the first answer and goes on with each later one.
    private void Answered(int number, long now)
    {
        if (number <= _answered)
        {
            return;
        }

        _answered = number;
        _since ??= now;
        _lastAnswer = now;
    }
}
