// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Diagnostics;

/// <summary>
/// The CPU card's facts. Line 1 is the chip, with the maker as its subscript only when no logo carries it; line 2 the
/// cores and threads; Golden adds line 3, the architecture.
/// </summary>
/// <param name="Brand">The maker's logo, or null for none.</param>
/// <param name="Maker">The maker, cleaned, such as "Intel".</param>
/// <param name="Chip">The chip, such as "Core i9-9980HK".</param>
/// <param name="Model">The processor's whole brand string, the chip's tooltip.</param>
/// <param name="Cores">The physical cores.</param>
/// <param name="Threads">The logical threads.</param>
/// <param name="Architecture">The machine's architecture, such as "x64".</param>
public sealed record CpuFacts(LogoBrand? Brand, CardFact Maker, CardFact Chip, CardFact? Model, CardFact Cores, CardFact Threads, CardFact Architecture);
