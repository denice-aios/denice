// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// What the orb shows (<see cref="IOrbDisplay"/>): a logo (<see cref="OrbLogo"/>), a logo that flips into a second logo
/// (<see cref="OrbLogoFlip"/>), a text (<see cref="OrbText"/>) or an image (<see cref="OrbImage"/>). The orb's core points
/// become it.
/// </summary>
public abstract record OrbContent
{
    /// <summary>Initializes a new instance of the <see cref="OrbContent"/> class. Only the orb's own contents derive from it.</summary>
    private protected OrbContent()
    {
    }
}
