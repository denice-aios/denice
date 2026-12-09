// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Diagnostics;

/// <summary>What the Diagnostics display holds: whether it is open, and the cards shown so far, which stay.</summary>
/// <param name="Open">Whether Diagnostics is open.</param>
/// <param name="Cards">The cards shown, in the order the script showed them.</param>
public sealed record DiagnosticsView(bool Open, IReadOnlyList<ShownCard> Cards);
