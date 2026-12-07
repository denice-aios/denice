// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// A test Diagnostics screen: it records each card it is asked to show, and each message card's message, in its
/// <see cref="ScriptRunLog"/>, then does
/// what the test chose (finish the entrance at once, never finish it, throw).
/// </summary>
public sealed class TestDiagnosticsDisplay : IDiagnosticsDisplay
{
    private readonly ScriptRunLog _log;
    private readonly Func<DiagnosticsCard, CancellationToken, Task> _show;

    private TestDiagnosticsDisplay(ScriptRunLog log, Func<DiagnosticsCard, CancellationToken, Task> show)
    {
        _log = log;
        _show = show;
    }

    /// <summary>Creates a screen whose every entrance ends at once.</summary>
    /// <param name="log">Where it records the cards.</param>
    /// <returns>The screen.</returns>
    public static IDiagnosticsDisplay Showing(ScriptRunLog log) => Create(log, (_, _) => Task.CompletedTask);

    /// <summary>Creates a screen that does what the test chose for each card.</summary>
    /// <param name="log">Where it records the cards.</param>
    /// <param name="show">What showing a card does: the task ends when its entrance ends.</param>
    /// <returns>The screen.</returns>
    public static IDiagnosticsDisplay Create(ScriptRunLog log, Func<DiagnosticsCard, CancellationToken, Task> show) =>
        new TestDiagnosticsDisplay(log ?? throw new ArgumentNullException(nameof(log)), show);

    /// <inheritdoc />
    public Task ShowAsync(DiagnosticsCard card, string? message, CancellationToken cancellation)
    {
        _log.Shown.Add(card);
        if (message is not null)
        {
            _log.Messages.Add(message);
        }

        return _show(card, cancellation);
    }
}
