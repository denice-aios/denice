// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// The check that the page answers the pointer: the page is asked to listen for the pointer
/// (<see cref="PageQuestions.Pointer"/>); once it listens, the pointer moves to where it already is and the page answers
/// where it saw it. Each check has its own number and the application-page revision it was asked of, and both answers repeat
/// them: an answer of another check, another revision or another browser is not this check's. Each stage is one run-output
/// line on the run's clock: <c>page check state=asked ms=...</c>, <c>page check state=answered pointer=x,y ms=...</c>, or
/// <c>page check state=cancelled ms=...</c> when the page is lost before it answered. Played by the browser's thread; its
/// stop is cancelled there too. One per browser.
/// </summary>
internal sealed class PageCheck
{
    private Stage _stage;
    private int _check;
    private long _revision;
    private BrowserHandle? _browser;
    private TaskCompletionSource? _answered;
    private CancellationTokenRegistration _stopping;

    private enum Stage
    {
        Idle,
        Listening,
        Moved,
    }

    /// <summary>
    /// Asks the page to listen for the pointer, and completes once it answered the pointer's move. A check still waiting
    /// ends cancelled first.
    /// </summary>
    /// <param name="browser">The live browser, its page loaded.</param>
    /// <param name="pageRevision">The application-page revision of its page; 0 for a page that is not one.</param>
    /// <param name="stopping">Cancelled on the browser's thread when the page is lost: the check ends cancelled.</param>
    /// <returns>A task that completes once the page answered.</returns>
    internal Task CheckAsync(BrowserHandle browser, long pageRevision, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(browser);
        Cancel();
        _check++;
        _revision = pageRevision;
        _browser = browser;
        _stage = Stage.Listening;
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _answered = answered;
        ServiceLookup.Get<IBrowserView>().RunScript(browser, PageQuestions.Pointer(_check, pageRevision));
        Line("state=asked");
        _stopping = stopping.Register(Cancel);
        return answered.Task;
    }

    /// <summary>One of the page's answers: once it listens, the pointer moves; its answer to the move ends the check.</summary>
    /// <param name="answer">The answer, without its prefix.</param>
    /// <param name="browser">The live browser.</param>
    /// <param name="pointer">Where the pointer is on the page.</param>
    internal void Answered(string answer, BrowserHandle browser, PagePoint pointer)
    {
        if (!ReferenceEquals(browser, _browser))
        {
            return;
        }

        if (_stage == Stage.Listening && string.Equals(answer, Tagged(PageQuestions.Listening), StringComparison.Ordinal))
        {
            _stage = Stage.Moved;
            ServiceLookup.Get<IBrowserView>().MouseMove(browser, pointer.X, pointer.Y, false);
        }
        else if (_stage == Stage.Moved && Seen(answer) is { } seen)
        {
            Line(string.Create(CultureInfo.InvariantCulture, $"state=answered pointer={seen.X},{seen.Y}"));
            End()?.TrySetResult();
        }
    }

    /// <summary>The page was lost before it answered: the check ends unanswered.</summary>
    internal void Cancel()
    {
        if (_stage != Stage.Idle)
        {
            Line("state=cancelled");
            End()?.TrySetCanceled();
        }
    }

    private static void Line(string text) =>
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"page check {text} ms={ServiceLookup.Get<IRunClock>().Milliseconds}"));

    // The answer's start for this check: "listening 3 7 " without its last space, or "pointer 3 7 ".
    private string Tagged(string answer) => string.Create(CultureInfo.InvariantCulture, $"{answer}{_check} {_revision}");

    // Where the page saw the pointer, from this check's answer "pointer 3 7 x y"; null for any other answer.
    private PagePoint? Seen(string answer)
    {
        string start = Tagged(PageQuestions.PointerAnswered) + " ";
        if (!answer.StartsWith(start, StringComparison.Ordinal))
        {
            return null;
        }

        string[] parts = answer[start.Length..].Split(' ');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int y)
            ? new PagePoint(x, y)
            : null;
    }

    // Ends the check: idle, its stop no longer heard; returns its completion, once.
    private TaskCompletionSource? End()
    {
        _stage = Stage.Idle;
        _browser = null;
        _stopping.Dispose();
        _stopping = default;
        TaskCompletionSource? answered = _answered;
        _answered = null;
        return answered;
    }
}
