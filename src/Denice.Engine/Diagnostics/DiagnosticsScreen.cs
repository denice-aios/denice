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
    private readonly List<ShownCard> _cards = [];
    private bool _open;
    private bool _hasFacts;
    private int _messages;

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

    /// <summary>Closes Diagnostics, and returns once the screen has closed it. The cards shown stay for when it opens again.</summary>
    /// <param name="cancellation">The caller's bound.</param>
    /// <returns>A task that completes once Diagnostics is closed.</returns>
    /// <exception cref="MessageException">The screen refused, or disconnected first.</exception>
    public async Task CloseAsync(CancellationToken cancellation)
    {
        _ = await _channel.RequestAsync(DiagnosticsMessages.Close, Empty.Value, cancellation).ConfigureAwait(false);
        Change(() => _open = false);
    }

    /// <summary>
    /// Shows a card, always asking the screen to open Diagnostics first (Tim: any show opens what it needs; the screen's
    /// open does nothing when it is open already, whoever opened or closed it), and returns once its entrance has ended. An OS or CPU card already shown stays, and is not shown again; every message is a card of its
    /// own, below the cards before it.
    /// </summary>
    /// <param name="card">The card.</param>
    /// <param name="message">A message card's message; <see langword="null"/> for every other card.</param>
    /// <param name="cancellation">The caller's bound.</param>
    /// <returns>A task that completes once the card is shown.</returns>
    /// <exception cref="ArgumentException">A message card has no message, or another card has one.</exception>
    /// <exception cref="InvalidOperationException">An OS or CPU card is shown before the facts are sent.</exception>
    /// <exception cref="MessageException">The screen refused, or disconnected first.</exception>
    public async Task ShowAsync(DiagnosticsCard card, string? message, CancellationToken cancellation)
    {
        ShownCard? shown = Next(card, message);
        await OpenAsync(cancellation).ConfigureAwait(false);

        if (shown is null)
        {
            return;
        }

        _ = await _channel.RequestAsync(DiagnosticsMessages.Show, shown, cancellation).ConfigureAwait(false);
        Change(() =>
        {
            if (!_cards.Exists(each => string.Equals(each.Key, shown.Key, StringComparison.Ordinal)))
            {
                _cards.Add(shown);
            }
        });
    }

    /// <summary>
    /// Returns once the screen has drawn everything sent before this call (the run's latest snapshot among it): the
    /// screen answers after its next animation frame has been drawn.
    /// </summary>
    /// <param name="cancellation">The caller's bound.</param>
    /// <returns>A task that completes once the screen has drawn it.</returns>
    /// <exception cref="MessageException">The screen refused, or disconnected first.</exception>
    public Task DrawnAsync(CancellationToken cancellation) => _channel.RequestAsync(DiagnosticsMessages.Drawn, Empty.Value, cancellation);

    /// <summary>Makes a change and sends the view it leaves, under one lock, so views go out in the order of their changes.</summary>
    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
            _channel.Publish(DiagnosticsMessages.View, new DiagnosticsView(_open, [.. _cards]));
        }
    }

    // The card to show next, or null when it is an OS or CPU card already shown. A message is keyed by its place among
    // the messages shown, counting the ones asked for and not yet shown.
    private ShownCard? Next(DiagnosticsCard card, string? message)
    {
        if ((card == DiagnosticsCard.Message) != (message is not null) || message is { Length: 0 })
        {
            throw new ArgumentException("A message card shows its message, and no other card has one.", nameof(message));
        }

        lock (_gate)
        {
            if (card == DiagnosticsCard.Message)
            {
                return new ShownCard($"message-{++_messages}", card, message);
            }

            if (!_hasFacts)
            {
                throw new InvalidOperationException("Diagnostics shows a card only after its facts are sent.");
            }

            string key = StrictEnumConverter<DiagnosticsCard>.WireName(card);
            return _cards.Exists(each => string.Equals(each.Key, key, StringComparison.Ordinal)) ? null : new ShownCard(key, card);
        }
    }
}
