// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The colour a text is lit in (<see cref="OrbText.Colour"/>): one solid colour (<see cref="OrbSolidColour"/>) or a
/// two-colour gradient from left to right (<see cref="OrbGradient"/>).
/// </summary>
public abstract record OrbColour
{
    /// <summary>Initializes a new instance of the <see cref="OrbColour"/> class. Only the orb's own colours derive from it.</summary>
    private protected OrbColour()
    {
    }
}
