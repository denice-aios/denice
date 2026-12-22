// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// A component's crash and wait as a test answers them (<see cref="ComponentCalls"/>), under either component's interface:
/// a crash does what the test chose (or is refused with the test's reason) and returns a new watch that counts its
/// disposals; a wait notes the watch it was given and returns the test's evidence at once, after what the test has the
/// component do as it recovers, or, with none, waits out its timeout on the test's clock and fails naming the condition the
/// test says is missing. Stopping the run stops the wait.
/// </summary>
internal sealed class TestComponentDiagnostics : IGraphicsDiagnostics, IApplicationDiagnostics
{
    private readonly ComponentCalls _calls;
    private readonly Action _crash;

    private TestComponentDiagnostics(ComponentCalls calls, Action crash)
    {
        _calls = calls;
        _crash = crash;
    }

    /// <inheritdoc />
    public RecoveryWatch Crash(CancellationToken stopping)
    {
        stopping.ThrowIfCancellationRequested();
        if (_calls.Refusal is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        _crash();
        return _calls.Armed();
    }

    /// <inheritdoc />
    public async Task<RecoveryEvidence> WaitAsync(RecoveryWatch? after, TimeSpan timeout, CancellationToken stopping)
    {
        _calls.Waited(after);
        if (_calls.Recovered is { } recovered)
        {
            _calls.Recovering?.Invoke();
            return recovered;
        }

        await Task.Delay(timeout, _calls.Clock, stopping).ConfigureAwait(false);
        throw new TimeoutException(_calls.Missing);
    }

    /// <summary>Creates the graphics' Diagnostics over the test's calls, its crash doing what the test chose.</summary>
    /// <param name="calls">What the test answers and observes.</param>
    /// <param name="crash">What an accepted crash does, such as asking the existing graphics trigger.</param>
    /// <returns>The graphics' Diagnostics.</returns>
    internal static IGraphicsDiagnostics Graphics(ComponentCalls calls, Action crash) => new TestComponentDiagnostics(calls, crash);

    /// <summary>Creates the web server's Diagnostics over the test's calls.</summary>
    /// <param name="calls">What the test answers and observes.</param>
    /// <returns>The web server's Diagnostics.</returns>
    internal static IApplicationDiagnostics Application(ComponentCalls calls) => new TestComponentDiagnostics(calls, () => { });
}
