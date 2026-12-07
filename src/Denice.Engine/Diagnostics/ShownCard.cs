// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine.Diagnostics;

/// <summary>
/// One card the Diagnostics display shows: the request to show it, and its place in the view. The OS and CPU cards are
/// each shown once, keyed by their wire names (<c>os</c>, <c>cpu</c>); every message the script shows is a card of its
/// own, keyed <c>message-1</c>, <c>message-2</c> and on in the order shown.
/// </summary>
/// <param name="Key">The card's key in the display.</param>
/// <param name="Card">The card.</param>
/// <param name="Message">A message card's message, exactly as the script wrote it; null for every other card.</param>
public sealed record ShownCard(string Key, DiagnosticsCard Card, string? Message = null);
