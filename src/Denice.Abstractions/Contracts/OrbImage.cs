// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// An image the orb's core morphs into, with no coin: a point file prebuilt ahead of time from a picture (eng/orb), in the
/// AAIE mark's point format (aaie-mark.json, 12,000 points, each with a colour). Denice never decodes a picture as it runs.
/// </summary>
/// <param name="File">The prebuilt point file.</param>
public sealed record OrbImage(string File) : OrbContent;
