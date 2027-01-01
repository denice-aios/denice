// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// A test orb display stack: it adds each showing it is asked for to the test's list, in order, then answers as the test
/// chose (shown at once, or refused).
/// </summary>
public sealed class TestOrbDisplay : IOrbDisplay
{
    private readonly List<OrbShowRequest> _asked;
    private readonly Func<OrbShowRequest, CancellationToken, Task<OrbShowingResult>> _answer;

    private TestOrbDisplay(List<OrbShowRequest> asked, Func<OrbShowRequest, CancellationToken, Task<OrbShowingResult>> answer)
    {
        _asked = asked;
        _answer = answer;
    }

    /// <inheritdoc />
    public Task<OrbShowingResult> ShowAsync(OrbShowRequest request, CancellationToken cancel)
    {
        _asked.Add(request);
        return _answer(request, cancel);
    }

    /// <summary>Creates a stack that answers each showing as the test chose.</summary>
    /// <param name="asked">Where it adds each showing asked for.</param>
    /// <param name="answer">How each showing ends.</param>
    /// <returns>The stack.</returns>
    internal static IOrbDisplay Answering(List<OrbShowRequest> asked, Func<OrbShowRequest, CancellationToken, Task<OrbShowingResult>> answer) => new TestOrbDisplay(asked, answer);

    /// <summary>Creates a stack that shows every showing at once, held for its hold.</summary>
    /// <param name="asked">Where it adds each showing asked for.</param>
    /// <returns>The stack.</returns>
    internal static IOrbDisplay Showing(List<OrbShowRequest> asked) =>
        Answering(asked, (request, _) => Task.FromResult(new OrbShowingResult(OrbShowingEnd.Shown, request.Hold, null)));
}
