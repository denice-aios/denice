// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine.Messages;

namespace Denice.Engine.Diagnostics;

/// <summary>
/// The diagnostics script's display port (<see cref="IDiagnosticsDisplay"/>) on the real Diagnostics screen: a card the
/// script shows is shown by <see cref="DiagnosticsScreen"/> over the screen channel, and the wait ends once its entrance
/// has ended; a step waits until the screen has drawn it Running. The script opens and closes Diagnostics through it too. The screen keeps its own wider surface (the facts,
/// the run's snapshots) for the code that runs the script; the script reaches only what its port names. One per process, registered in the assembly's
/// Register method: the run's screen opens it on itself (<see cref="DiagnosticsScreen.AttachDisplay"/>) before the
/// script runs.
/// </summary>
internal sealed class DiagnosticsDisplay : IDiagnosticsDisplay
{
    /// <summary>How long a step waits for its page to come back before the run fails.</summary>
    internal static readonly TimeSpan PageReturnLimit = TimeSpan.FromSeconds(15);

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
    public Task OpenAsync(CancellationToken cancellation) => Screen().OpenAsync(cancellation);

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The port is not open on a screen.</exception>
    public Task CloseAsync(CancellationToken cancellation) => Screen().CloseAsync(cancellation);

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The port is not open on a screen.</exception>
    public Task ShowAsync(DiagnosticsCard card, string? message, CancellationToken cancellation) => Screen().ShowAsync(card, message, cancellation);

    /// <inheritdoc />
    /// <remarks>
    /// When the page goes away before it answers (its browser is being replaced after a crash of the web engine's
    /// graphics), the step waits for the page that replaces it and asks again, up to <see cref="PageReturnLimit"/>, so the
    /// step is still shown before it runs (Tim: "WE shold probably have the page advance to the next step visually (BEFORE
    /// we run it)").
    /// </remarks>
    /// <exception cref="InvalidOperationException">The port is not open on a screen.</exception>
    /// <exception cref="TimeoutException">The page did not come back within the limit.</exception>
    public async Task DrawnAsync(CancellationToken cancellation)
    {
        using var limit = new CancellationTokenSource(PageReturnLimit, ServiceLookup.Get<TimeProvider>());
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
        while (true)
        {
            try
            {
                await Screen().DrawnAsync(both.Token).ConfigureAwait(false);
                return;
            }
            catch (MessageException gone) when (string.Equals(gone.Code, MessageFaults.Disconnected, StringComparison.Ordinal))
            {
                // The page went away before it answered; the next ask waits for the page that replaces it.
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellation.IsCancellationRequested)
            {
                throw new TimeoutException($"The page did not come back within {PageReturnLimit.TotalSeconds:0} s to show the step.");
            }
        }
    }

    /// <summary>Opens the port on the run's Diagnostics screen; the cards the script shows go to it.</summary>
    /// <param name="screen">The core's side of the Diagnostics display.</param>
    internal void Open(DiagnosticsScreen screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        Volatile.Write(ref _screen, screen);
    }

    private DiagnosticsScreen Screen() =>
        Volatile.Read(ref _screen) ?? throw new InvalidOperationException("The Diagnostics display is not open on a screen.");
}
