// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// The check that the page answers once its graphics are back Up after a Down: the page is asked to listen for the
/// pointer (<see cref="PageQuestions.Pointer"/>); once it listens, the pointer moves to where it already is and the page
/// answers where it saw it. Each stage is one run-output line on the run's clock: <c>page check state=asked ms=...</c>,
/// <c>page check state=answered pointer=x,y ms=...</c>, or <c>page check state=cancelled ms=...</c> when the page is
/// lost before it answered. Played by the browser's thread. One per browser.
/// </summary>
internal sealed class PageCheck
{
    private Stage _stage;

    private enum Stage
    {
        Idle,
        Listening,
        Moved,
    }

    /// <summary>Asks the page to listen for the pointer.</summary>
    /// <param name="browser">The live browser, its page loaded.</param>
    internal void Start(BrowserHandle browser)
    {
        _stage = Stage.Listening;
        ServiceLookup.Get<IBrowserView>().RunScript(browser, PageQuestions.Pointer);
        Line("state=asked");
    }

    /// <summary>One of the page's answers: once it listens, the pointer moves; its answer to the move ends the check.</summary>
    /// <param name="answer">The answer, without its prefix.</param>
    /// <param name="browser">The live browser.</param>
    /// <param name="pointer">Where the pointer is on the page.</param>
    internal void Answered(string answer, BrowserHandle browser, PagePoint pointer)
    {
        if (_stage == Stage.Listening && string.Equals(answer, PageQuestions.Listening, StringComparison.Ordinal))
        {
            _stage = Stage.Moved;
            ServiceLookup.Get<IBrowserView>().MouseMove(browser, pointer.X, pointer.Y, false);
        }
        else if (_stage == Stage.Moved && Seen(answer) is { } seen)
        {
            _stage = Stage.Idle;
            Line(string.Create(CultureInfo.InvariantCulture, $"state=answered pointer={seen.X},{seen.Y}"));
        }
    }

    /// <summary>The page was lost before it answered: the check ends unanswered.</summary>
    internal void Cancel()
    {
        if (_stage != Stage.Idle)
        {
            _stage = Stage.Idle;
            Line("state=cancelled");
        }
    }

    // Where the page saw the pointer, from its answer "pointer x y"; null for any other answer.
    private static PagePoint? Seen(string answer)
    {
        string[] parts = answer.Split(' ');
        return parts.Length == 3
            && string.Equals(parts[0] + " ", PageQuestions.PointerAnswered, StringComparison.Ordinal)
            && int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int y)
            ? new PagePoint(x, y)
            : null;
    }

    private static void Line(string text) =>
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"page check {text} ms={ServiceLookup.Get<IRunClock>().Milliseconds}"));
}
