// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// A test Diagnostics screen: it records each card it is asked to show, each message card's message, and each time it is
/// asked to open or close Diagnostics (which then does what the test chose, done at once unless told otherwise), in its
/// <see cref="ScriptRunLog"/>, then does what the test chose (finish the entrance at once, never finish it, throw). Asked
/// whether it has drawn what was sent, it records the run's latest snapshot as the one drawn, then does what the test
/// chose (draw at once unless told otherwise).
/// </summary>
public sealed class TestDiagnosticsDisplay : IDiagnosticsDisplay
{
    private readonly ScriptRunLog _log;
    private readonly Func<DiagnosticsCard, CancellationToken, Task> _show;
    private readonly Func<CancellationToken, Task> _drawn;
    private readonly Func<string, CancellationToken, Task> _door;

    private TestDiagnosticsDisplay(ScriptRunLog log, Func<DiagnosticsCard, CancellationToken, Task> show, Func<CancellationToken, Task> drawn, Func<string, CancellationToken, Task> door)
    {
        _log = log;
        _show = show;
        _drawn = drawn;
        _door = door;
    }

    /// <summary>Creates a screen whose every entrance ends at once.</summary>
    /// <param name="log">Where it records the cards.</param>
    /// <returns>The screen.</returns>
    public static IDiagnosticsDisplay Showing(ScriptRunLog log) => Create(log, (_, _) => Task.CompletedTask);

    /// <summary>Creates a screen that does what the test chose for each card, and draws what it is sent at once.</summary>
    /// <param name="log">Where it records the cards.</param>
    /// <param name="show">What showing a card does: the task ends when its entrance ends.</param>
    /// <returns>The screen.</returns>
    public static IDiagnosticsDisplay Create(ScriptRunLog log, Func<DiagnosticsCard, CancellationToken, Task> show) =>
        Create(log, show, _ => Task.CompletedTask);

    /// <summary>Creates a screen that does what the test chose for each card and for each wait until it has drawn.</summary>
    /// <param name="log">Where it records the cards and what it drew.</param>
    /// <param name="show">What showing a card does: the task ends when its entrance ends.</param>
    /// <param name="drawn">What the wait until it has drawn does: the task ends when it has drawn.</param>
    /// <returns>The screen.</returns>
    public static IDiagnosticsDisplay Create(ScriptRunLog log, Func<DiagnosticsCard, CancellationToken, Task> show, Func<CancellationToken, Task> drawn) =>
        new TestDiagnosticsDisplay(log ?? throw new ArgumentNullException(nameof(log)), show, drawn, (_, _) => Task.CompletedTask);

    /// <summary>Creates a screen whose every entrance ends at once and which opens and closes Diagnostics as the test chose.</summary>
    /// <param name="log">Where it records the cards and each open and close.</param>
    /// <param name="door">What opening (<c>open</c>) or closing (<c>close</c>) does: the task ends when it is done.</param>
    /// <returns>The screen.</returns>
    public static IDiagnosticsDisplay Opening(ScriptRunLog log, Func<string, CancellationToken, Task> door) =>
        new TestDiagnosticsDisplay(log ?? throw new ArgumentNullException(nameof(log)), (_, _) => Task.CompletedTask, _ => Task.CompletedTask, door);

    /// <inheritdoc />
    public Task OpenAsync(CancellationToken cancellation)
    {
        _log.Doors.Add("open");
        return _door("open", cancellation);
    }

    /// <inheritdoc />
    public Task CloseAsync(CancellationToken cancellation)
    {
        _log.Doors.Add("close");
        return _door("close", cancellation);
    }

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

    /// <inheritdoc />
    public Task DrawnAsync(CancellationToken cancellation)
    {
        _log.Drawn.Add(_log.Snapshots[^1]);
        return _drawn(cancellation);
    }
}
