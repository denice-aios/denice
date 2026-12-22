// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;
using System.Threading.Tasks;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The Diagnostics screen, as the diagnostics script drives it: a script action asks for a card, and the screen brings
/// it in with its entrance (Tim: "THEN both will come in from being shown (we'll need an animation on that).  AS there
/// is no remove once shown they STAY."). Cards appear in the order the script shows them. A run starts with Diagnostics
/// closed; the script opens and closes it, and showing a card opens it first when it is closed (Tim: any show should open
/// what the show requires).
/// </summary>
public interface IDiagnosticsDisplay
{
    /// <summary>Opens Diagnostics; nothing changes when it is open already.</summary>
    /// <param name="cancellation">Ends the wait when the run is stopped.</param>
    /// <returns>A task that completes once Diagnostics is open (after the display's slide).</returns>
    Task OpenAsync(CancellationToken cancellation);

    /// <summary>Closes Diagnostics; nothing changes when it is closed already. The cards shown stay for when it opens again.</summary>
    /// <param name="cancellation">Ends the wait when the run is stopped.</param>
    /// <returns>A task that completes once Diagnostics is closed (after the display's slide).</returns>
    Task CloseAsync(CancellationToken cancellation);

    /// <summary>Shows a card, opening Diagnostics first when it is closed; the card stays shown.</summary>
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
