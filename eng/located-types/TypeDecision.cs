// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.LocatedTypes;

/// <summary>One entry of the temporary decisions file (<see cref="TypeDecisions"/>).</summary>
/// <param name="Type">The metadata name of the type decided.</param>
/// <param name="Category">Its category.</param>
/// <param name="Commit">The commit the decision was made at.</param>
/// <param name="Reason">Why, as the decision says.</param>
/// <param name="Debt">The follow-up work the decision marks, when it marks any.</param>
internal sealed record TypeDecision(string Type, string Category, string Commit, string? Reason, string? Debt);
