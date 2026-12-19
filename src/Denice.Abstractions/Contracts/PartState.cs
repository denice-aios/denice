// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A part's state, as it reports it to the one status door (<see cref="IStatus"/>): Up or Down only. "Back" is Down
/// then Up; "Degraded" is only the orb's look, never a state. A part that has not reported yet is Unknown, which is not a
/// state either.
/// </summary>
public enum PartState
{
    /// <summary>The part is working.</summary>
    Up,

    /// <summary>The part has stopped working.</summary>
    Down,
}
