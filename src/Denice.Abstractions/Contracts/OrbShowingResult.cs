// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>How one showing on the orb's stack ended (<see cref="IOrbDisplay.ShowAsync"/>).</summary>
/// <param name="End">How it ended.</param>
/// <param name="Held">How long it was held fully formed.</param>
/// <param name="Reason">Why it ended so, or <see langword="null"/> when it was shown.</param>
public sealed record OrbShowingResult(OrbShowingEnd End, TimeSpan Held, string? Reason);
