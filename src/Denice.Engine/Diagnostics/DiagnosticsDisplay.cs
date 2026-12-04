// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine.Diagnostics;

/// <summary>
/// The diagnostics script's display port (<see cref="IDiagnosticsDisplay"/>) on the real Diagnostics screen: a card the
/// script shows is shown by <see cref="DiagnosticsScreen"/> over the screen channel, and the wait ends once its entrance
/// has ended. The screen keeps its own wider surface (the facts, the run's snapshots, opening Diagnostics) for the code
/// that runs the script; the script reaches only what its port names.
/// </summary>
public sealed class DiagnosticsDisplay : IDiagnosticsDisplay
{
    private readonly DiagnosticsScreen _screen;

    private DiagnosticsDisplay(DiagnosticsScreen screen) => _screen = screen;

    /// <summary>Creates the port over the Diagnostics screen.</summary>
    /// <param name="screen">The core's side of the Diagnostics display.</param>
    /// <returns>The port.</returns>
    public static IDiagnosticsDisplay Create(DiagnosticsScreen screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        return new DiagnosticsDisplay(screen);
    }

    /// <inheritdoc />
    public Task ShowAsync(DiagnosticsCard card, CancellationToken cancellation) => _screen.ShowAsync(card, cancellation);
}
