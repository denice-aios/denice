// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;
using Denice.Abstractions.Contracts;

namespace Denice.Scripting.Actions;

/// <summary>What the <c>diagnostics.show</c> action does (<see cref="DiagnosticsActions"/>).</summary>
internal interface IDiagnosticsActions
{
    /// <summary>
    /// Shows a card on the Diagnostics screen and returns once its entrance has ended: Passed when it is shown. An entrance
    /// longer than <see cref="DiagnosticsActions.ShownLimit"/> on the lookup's clock fails the step.
    /// </summary>
    /// <param name="card">The card.</param>
    /// <param name="message">The message card's message; <see langword="null"/> for any other card.</param>
    /// <param name="stopping">The run's stop token.</param>
    void Show(DiagnosticsCard card, string? message, CancellationToken stopping);
}
