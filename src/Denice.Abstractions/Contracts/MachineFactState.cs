// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Whether a <see cref="MachineFact{T}"/> has a value. A fact with no value shows as Unknown, with the reason in its
/// tooltip and its accessible name; a fact that doesn't apply on this machine isn't shown.
/// </summary>
public enum MachineFactState
{
    /// <summary>The fact has a value.</summary>
    Known,

    /// <summary>The fact applies to this machine, but it has no value; the reason says why.</summary>
    Unknown,

    /// <summary>The fact doesn't apply to this machine (for example a second kind of core on a machine with one kind),
    /// so it isn't shown.</summary>
    NotApplicable,
}
