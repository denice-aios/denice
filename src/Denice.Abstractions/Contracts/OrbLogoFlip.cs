// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A logo that flips into a second logo: the coin shows its front logo, then turns to show the second on its back (the boot
/// show's logo to logo coin flip).
/// </summary>
/// <param name="Front">The logo on the coin's front.</param>
/// <param name="Back">The logo on the coin's back, which it flips into.</param>
public sealed record OrbLogoFlip(OrbLogo Front, OrbLogo Back) : OrbContent;
