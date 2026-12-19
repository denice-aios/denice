// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// The state a branch carries (DN0109), and whether a null check shows the branch can never be taken.
/// </summary>
internal sealed class BranchOutcome
{
    /// <summary>Initializes a new instance of the <see cref="BranchOutcome"/> class.</summary>
    /// <param name="state">The state on the branch.</param>
    /// <param name="feasible">Whether the branch can be taken.</param>
    public BranchOutcome(OwnershipState state, bool feasible)
    {
        State = state;
        Feasible = feasible;
    }

    /// <summary>Gets the state on the branch.</summary>
    public OwnershipState State { get; }

    /// <summary>Gets a value indicating whether the branch can be taken.</summary>
    public bool Feasible { get; }
}
