// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.Desktop.Browser;

/// <summary>
/// What Denice asks the page it shows, run in the page's main frame, and how the page answers: one console line,
/// <c>denice:answer ...</c>, which the browser's state keeps until it is taken (<see cref="BrowserState.TakeAnswer"/>).
/// Any page answers: the questions need nothing of the page itself.
/// </summary>
internal static class PageQuestions
{
    /// <summary>The start of each answer's console line.</summary>
    internal const string Answer = "denice:answer ";

    /// <summary>The answer to <see cref="Frame"/>, before its number.</summary>
    internal const string FrameAnswered = "frame ";

    /// <summary>The answer the page gives once it listens for the pointer (<see cref="Pointer"/>), before its check and revision.</summary>
    internal const string Listening = "listening ";

    /// <summary>The answer to the pointer's move, before its check, its revision and the page's x and y.</summary>
    internal const string PointerAnswered = "pointer ";

    /// <summary>
    /// Asks the page to listen for the pointer's next move, and to say once it listens; it then answers the move with
    /// where the page saw it. Both answers repeat the check's number and the page revision it was asked of:
    /// <c>listening 3 7</c>, <c>pointer 3 7 960 540</c>.
    /// </summary>
    /// <param name="check">The check's number.</param>
    /// <param name="revision">The application-page revision the check is asked of; 0 for a page that is not one.</param>
    /// <returns>The script.</returns>
    internal static string Pointer(int check, long revision)
    {
        string tag = string.Create(CultureInfo.InvariantCulture, $"{check} {revision}");
        return "addEventListener('mousemove', e => console.debug('" + Answer + PointerAnswered + tag + " ' + e.clientX + ' ' + e.clientY), { once: true }); console.debug('" + Answer + Listening + tag + "');";
    }

    /// <summary>
    /// Asks the page to answer in its next animation frame. The page runs a frame only when Denice asks for one and its
    /// graphics process answered the frame before (external begin frames), so the answer comes only while the page draws.
    /// </summary>
    /// <param name="number">The question's number, which the answer repeats.</param>
    /// <returns>The script.</returns>
    internal static string Frame(int number) => string.Create(CultureInfo.InvariantCulture, $"requestAnimationFrame(() => console.debug('{Answer}{FrameAnswered}{number}'));");
}
