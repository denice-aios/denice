// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>A two-colour gradient running from left to right across a text's letters and their points.</summary>
/// <param name="Left">The colour at its left.</param>
/// <param name="Right">The colour at its right.</param>
public sealed record OrbGradient(OrbSolidColour Left, OrbSolidColour Right) : OrbColour;
