// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A logo on the orb's coin: its parts as the coin's shapes, in the shape of the embedded AAIE coin's file
/// (aaie-coin.json), the core's points spread over their faces. The coin is only for a logo.
/// </summary>
/// <param name="File">The logo's coin file, or <see langword="null"/> for the embedded Adaptive AI Enterprise mark and coin.</param>
public sealed record OrbLogo(string? File) : OrbContent;
