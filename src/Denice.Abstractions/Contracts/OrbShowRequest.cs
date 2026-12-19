// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>One thing the orb is asked to show (<see cref="IOrbDisplay"/>).</summary>
/// <param name="Content">What to show.</param>
/// <param name="Hold">How long it holds once fully formed: forming and releasing are not counted.</param>
/// <param name="Priority">Its priority on the stack.</param>
public sealed record OrbShowRequest(OrbContent Content, TimeSpan Hold, OrbPriority Priority);
