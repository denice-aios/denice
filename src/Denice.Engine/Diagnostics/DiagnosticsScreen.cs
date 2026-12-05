// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine.Messages;

namespace Denice.Engine.Diagnostics;

/// <summary>
/// The core's side of the Diagnostics display, over the screen channel. It keeps what the display holds (open or not,
/// and the cards shown, which stay) and sends it as the retained view after each change, so a page that loads later
/// draws the same at once. The screen draws only what this sends.
/// </summary>
public sealed class DiagnosticsScreen
{
    private readonly ScreenChannel _channel;
    private readonly Lock _gate = new();
    private readonly List<DiagnosticsCard> _cards = [];
    private bool _open;
    private bool _hasFacts;

    private DiagnosticsScreen(ScreenChannel channel) => _channel = channel;

    /// <summary>Creates the Diagnostics display's core side.</summary>
    /// <param name="channel">The screen channel.</param>
    /// <returns>The display.</returns>
    public static DiagnosticsScreen Create(ScreenChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return new DiagnosticsScreen(channel);
    }

    /// <summary>
    /// Makes this screen the one the diagnostics script's display port (<see cref="IDiagnosticsDisplay"/>, from the lookup)
    /// shows its cards on; call before the script is loaded.
    /// </summary>
    public void AttachDisplay() => ServiceLookup.Get<DiagnosticsDisplay>().Open(this);

    /// <summary>Sends the facts the cards draw; call before a card is shown.</summary>
    /// <param name="facts">The facts.</param>
    public void ShowFacts(DiagnosticsFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        _channel.Publish(DiagnosticsMessages.Facts, facts);
        lock (_gate)
        {
            _hasFacts = true;
        }
    }

    /// <summary>Sends the run's latest snapshot to the runner panel.</summary>
    /// <param name="run">The snapshot.</param>
    public void ShowRun(DiagnosticsRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        _channel.Publish(DiagnosticsMessages.Run, run);
    }

    /// <summary>Opens Diagnostics, and returns once the screen has opened it.</summary>
    /// <param name="cancellation">The caller's bound.</param>
    /// <returns>A task that completes once Diagnostics is open.</returns>
    /// <exception cref="MessageException">The screen refused, or disconnected first.</exception>
    public async Task OpenAsync(CancellationToken cancellation)
    {
        _ = await _channel.RequestAsync(DiagnosticsMessages.Open, Empty.Value, cancellation).ConfigureAwait(false);
        Change(() => _open = true);
    }

    /// <summary>Shows a card, and returns once its entrance has ended. A card already shown stays, and is not shown again.</summary>
    /// <param name="card">The card.</param>
    /// <param name="cancellation">The caller's bound.</param>
    /// <returns>A task that completes once the card is shown.</returns>
    /// <exception cref="InvalidOperationException">The facts have not been sent.</exception>
    /// <exception cref="MessageException">The screen refused, or disconnected first.</exception>
    public async Task ShowAsync(DiagnosticsCard card, CancellationToken cancellation)
    {
        lock (_gate)
        {
            if (!_hasFacts)
            {
                throw new InvalidOperationException("Diagnostics shows a card only after its facts are sent.");
            }

            if (_cards.Contains(card))
            {
                return;
            }
        }

        _ = await _channel.RequestAsync(DiagnosticsMessages.Show, new ShowCard(card), cancellation).ConfigureAwait(false);
        Change(() =>
        {
            if (!_cards.Contains(card))
            {
                _cards.Add(card);
            }
        });
    }

    /// <summary>Makes a change and sends the view it leaves, under one lock, so views go out in the order of their changes.</summary>
    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
            _channel.Publish(DiagnosticsMessages.View, new DiagnosticsView(_open, [.. _cards]));
        }
    }
}
