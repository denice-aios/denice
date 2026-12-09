// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;
using System.Threading.Tasks;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The Diagnostics screen, as the diagnostics script drives it: a script action asks for a card, and the screen brings
/// it in with its entrance (Tim: "THEN both will come in from being shown (we'll need an animation on that).  AS there
/// is no remove once shown they STAY."). Cards appear in the order the script shows them.
/// </summary>
public interface IDiagnosticsDisplay
{
    /// <summary>Shows a card; it stays shown.</summary>
    /// <param name="card">The card.</param>
    /// <param name="message">The message a <see cref="DiagnosticsCard.Message"/> card shows, exactly as the script wrote
    /// it; <see langword="null"/> for every other card.</param>
    /// <param name="cancellation">Ends the wait when the run is stopped.</param>
    /// <returns>A task that completes when the card has finished coming in (its entrance has ended).</returns>
    /// <exception cref="System.ArgumentException">A message card has no message, or another card has one.</exception>
    Task ShowAsync(DiagnosticsCard card, string? message, CancellationToken cancellation);

    /// <summary>
    /// Waits until the screen has drawn everything sent to it before this call, such as the run's step now Running, so a
    /// step runs only once the page shows it (Tim: "WE shold probably have the page advance to the next step visually
    /// (BEFORE we run it) and it can affect the page.").
    /// </summary>
    /// <param name="cancellation">Ends the wait when the run is stopped.</param>
    /// <returns>A task that completes once the screen has drawn it.</returns>
    Task DrawnAsync(CancellationToken cancellation);
}
