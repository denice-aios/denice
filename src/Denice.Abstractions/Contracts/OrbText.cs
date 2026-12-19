// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A text written in the orb, in one of the built-in fonts: each letter given a little depth, the core's points over its
/// front, back and sides; no coin. Text that needs shaping (Arabic, Hebrew, Indic, Thai) and emoji are refused.
/// </summary>
/// <param name="Text">The text.</param>
/// <param name="Font">The built-in font it is written in.</param>
public sealed record OrbText(string Text, OrbFont Font) : OrbContent
{
    /// <summary>Gets the weight it is written in: regular unless asked.</summary>
    public OrbWeight Weight { get; init; }

    /// <summary>
    /// Gets the colour its letters and their points are lit in: a solid colour (<see cref="OrbSolidColour"/>) or a
    /// gradient across it from left to right (<see cref="OrbGradient"/>); <see langword="null"/> for the orb core's own light.
    /// </summary>
    public OrbColour? Colour { get; init; }
}
