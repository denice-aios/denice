// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The transfer functions DN0109's flow walker (<see cref="OwnershipFlowDriver"/>) calls: how a block, a branch and a
/// scope exit change the state, and how two states merge.
/// </summary>
internal interface IOwnershipTransfer
{
    /// <summary>Returns the state a body starts from.</summary>
    /// <returns>The state.</returns>
    OwnershipState Initial();

    /// <summary>Carries a state through a block's operations.</summary>
    /// <param name="block">The block.</param>
    /// <param name="input">The state at its start, which the call may change.</param>
    /// <param name="reachable">Whether the walk reaches the block from the entry, rather than only past a branch a null
    /// check rules out.</param>
    /// <returns>The state at its end.</returns>
    OwnershipState Flow(BasicBlock block, OwnershipState input, bool reachable);

    /// <summary>Carries a state along a branch out of a block.</summary>
    /// <param name="source">The block.</param>
    /// <param name="branch">The branch.</param>
    /// <param name="input">The state at the block's end, which the call may change.</param>
    /// <returns>The state on the branch, and whether the branch can be taken.</returns>
    BranchOutcome FlowBranch(BasicBlock source, FlowBranch branch, OwnershipState input);

    /// <summary>Drops what is known about locals and flow captures whose scope a branch leaves.</summary>
    /// <param name="state">The state, which the call may change.</param>
    /// <param name="locals">The locals.</param>
    /// <param name="captures">The flow captures.</param>
    void LeaveScopes(OwnershipState state, IEnumerable<ILocalSymbol> locals, IEnumerable<CaptureId> captures);

    /// <summary>Merges the states two paths bring to one point.</summary>
    /// <param name="first">One state.</param>
    /// <param name="second">The other state.</param>
    /// <returns>The merged state.</returns>
    OwnershipState Merge(OwnershipState first, OwnershipState second);
}
