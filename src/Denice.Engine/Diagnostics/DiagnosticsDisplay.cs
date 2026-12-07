// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine.Diagnostics;

/// <summary>
/// The diagnostics script's display port (<see cref="IDiagnosticsDisplay"/>) on the real Diagnostics screen: a card the
/// script shows is shown by <see cref="DiagnosticsScreen"/> over the screen channel, and the wait ends once its entrance
/// has ended. The screen keeps its own wider surface (the facts, the run's snapshots, opening Diagnostics) for the code
/// that runs the script; the script reaches only what its port names. One per process, registered in the assembly's
/// Register method: the run's screen opens it on itself (<see cref="DiagnosticsScreen.AttachDisplay"/>) before the
/// script runs.
/// </summary>
internal sealed class DiagnosticsDisplay : IDiagnosticsDisplay
{
    private DiagnosticsScreen? _screen;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiagnosticsDisplay"/> class, not yet open on a screen. Made only in the
    /// assembly's Register method.
    /// </summary>
    internal DiagnosticsDisplay()
    {
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The port is not open on a screen.</exception>
    public Task ShowAsync(DiagnosticsCard card, string? message, CancellationToken cancellation) =>
        (Volatile.Read(ref _screen) ?? throw new InvalidOperationException("The Diagnostics display is not open on a screen.")).ShowAsync(card, message, cancellation);

    /// <summary>Opens the port on the run's Diagnostics screen; the cards the script shows go to it.</summary>
    /// <param name="screen">The core's side of the Diagnostics display.</param>
    internal void Open(DiagnosticsScreen screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        Volatile.Write(ref _screen, screen);
    }
}
