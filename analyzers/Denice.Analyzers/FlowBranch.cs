// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// One edge DN0109's flow analysis carries a state along: a control flow branch, or an edge the analysis adds for a
/// finally region (into it, and out of its last block to where the branch was going), as CA2000's walker adds them.
/// </summary>
internal sealed class FlowBranch
{
    private FlowBranch(
        BasicBlock? destination,
        ControlFlowBranchSemantics kind,
        IOperation? value,
        ControlFlowConditionKind condition,
        ImmutableArray<ControlFlowRegion> finallyRegions,
        ImmutableArray<ControlFlowRegion> leavingRegions)
    {
        Destination = destination;
        Kind = kind;
        Value = value;
        Condition = condition;
        FinallyRegions = finallyRegions;
        LeavingRegions = leavingRegions;
    }

    /// <summary>Gets the block the edge goes to, if any.</summary>
    public BasicBlock? Destination { get; }

    /// <summary>Gets the branch's semantics: regular, return, throw, and so on.</summary>
    public ControlFlowBranchSemantics Kind { get; }

    /// <summary>Gets the branch value: the condition, the returned value or the thrown value.</summary>
    public IOperation? Value { get; }

    /// <summary>Gets when a conditional edge is taken.</summary>
    public ControlFlowConditionKind Condition { get; }

    /// <summary>Gets the finally regions the branch runs, innermost first.</summary>
    public ImmutableArray<ControlFlowRegion> FinallyRegions { get; }

    /// <summary>Gets the regions the branch leaves.</summary>
    public ImmutableArray<ControlFlowRegion> LeavingRegions { get; }

    /// <summary>Gets the locals whose scope the branch leaves.</summary>
    public IEnumerable<ILocalSymbol> LeavingLocals => NestedLeavingRegions().SelectMany(region => region.Locals);

    /// <summary>Gets the flow captures whose scope the branch leaves.</summary>
    public IEnumerable<CaptureId> LeavingCaptures => NestedLeavingRegions().SelectMany(region => region.CaptureIds);

    /// <summary>Makes the edge of a control flow branch.</summary>
    /// <param name="branch">The branch.</param>
    /// <returns>The edge.</returns>
    public static FlowBranch Of(ControlFlowBranch branch)
    {
        ControlFlowConditionKind sourceCondition = branch.Source.ConditionKind;
        ControlFlowConditionKind condition = branch.IsConditionalSuccessor || sourceCondition == ControlFlowConditionKind.None
            ? sourceCondition
            : Negate(sourceCondition);
        return new FlowBranch(branch.Destination, branch.Semantics, branch.Source.BranchValue, condition, branch.FinallyRegions, branch.LeavingRegions);
    }

    /// <summary>Makes a plain edge to a block.</summary>
    /// <param name="destination">The block.</param>
    /// <returns>The edge.</returns>
    public static FlowBranch To(BasicBlock destination) =>
        new(destination, ControlFlowBranchSemantics.Regular, null, ControlFlowConditionKind.None, ImmutableArray<ControlFlowRegion>.Empty, ImmutableArray<ControlFlowRegion>.Empty);

    /// <summary>Returns the edge into a finally region the branch runs first, keeping the branch's value and condition.</summary>
    /// <param name="destination">The finally region's first block.</param>
    /// <returns>The edge.</returns>
    public FlowBranch IntoFinally(BasicBlock destination) =>
        new(destination, Kind, Value, Condition, ImmutableArray<ControlFlowRegion>.Empty, ImmutableArray<ControlFlowRegion>.Empty);

    /// <summary>Returns the edge out of a finally region's last block to the branch's own destination.</summary>
    /// <returns>The edge.</returns>
    public FlowBranch OutOfFinally() => new(Destination, Kind, null, ControlFlowConditionKind.None, FinallyRegions, LeavingRegions);

    private static ControlFlowConditionKind Negate(ControlFlowConditionKind condition) =>
        condition == ControlFlowConditionKind.WhenTrue ? ControlFlowConditionKind.WhenFalse : ControlFlowConditionKind.WhenTrue;

    private static IEnumerable<ControlFlowRegion> Nested(ControlFlowRegion region) =>
        new[] { region }.Concat(region.NestedRegions.SelectMany(Nested));

    private IEnumerable<ControlFlowRegion> NestedLeavingRegions() => LeavingRegions.SelectMany(Nested).Distinct();
}
