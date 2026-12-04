// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine.Diagnostics;

/// <summary>Which card to show.</summary>
/// <param name="Card">The card.</param>
public sealed record ShowCard(DiagnosticsCard Card);
