// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>One solid colour, as <c>#rrggbb</c> gives it.</summary>
/// <param name="Red">Its red, 0 to 255.</param>
/// <param name="Green">Its green, 0 to 255.</param>
/// <param name="Blue">Its blue, 0 to 255.</param>
public sealed record OrbSolidColour(byte Red, byte Green, byte Blue) : OrbColour;
