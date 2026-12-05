// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;
using System.Threading.Tasks;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The Diagnostics screen, as the diagnostics script drives it: a script action asks for a card, and the screen brings
/// it in with its entrance (Tim: "THEN both will come in from being shown (we'll need an animation on that).  AS there
/// is no remove once shown they STAY.").
/// </summary>
public interface IDiagnosticsDisplay
{
    /// <summary>Shows a card; it stays shown.</summary>
    /// <param name="card">The card.</param>
    /// <param name="cancellation">Ends the wait when the run is stopped.</param>
    /// <returns>A task that completes when the card has finished coming in (its entrance has ended).</returns>
    Task ShowAsync(DiagnosticsCard card, CancellationToken cancellation);
}
