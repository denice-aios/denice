// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// Walks one control flow graph to a fixed point for DN0109, as CA2000's walker does: blocks in ordinal order from a
/// work list; a branch that leaves a try runs its finally regions first, and the last block of a finally region goes on to
/// every destination that entered it; a catch region starts from the merged states at the start of its try region and at
/// every branch out of it; a block reached again from the same single branch takes the new state as it is, and any other
/// block merges the new state into what it had.
/// </summary>
internal sealed class OwnershipFlowDriver
{
    private readonly ControlFlowGraph _graph;
    private readonly IOwnershipTransfer _transfer;
    private readonly OwnershipState?[] _inputs;
    private readonly BranchKey?[] _uniqueInput;
    private readonly bool[] _hasUniqueEntry;
    private readonly Dictionary<int, List<FlowBranch>> _finallySuccessors = new();
    private readonly Dictionary<ControlFlowRegion, OwnershipState> _catchInputs = new();
    private readonly Dictionary<int, OwnershipState> _infeasibleInputs = new();
    private readonly Dictionary<int, int> _loopRanges = new();
    private readonly SortedSet<int> _worklist = new();
    private readonly SortedSet<int> _pending;
    private readonly HashSet<int> _unreachable = new();

    /// <summary>Initializes a new instance of the <see cref="OwnershipFlowDriver"/> class.</summary>
    /// <param name="graph">The graph.</param>
    /// <param name="transfer">The transfer functions.</param>
    public OwnershipFlowDriver(ControlFlowGraph graph, IOwnershipTransfer transfer)
    {
        _graph = graph;
        _transfer = transfer;
        _inputs = new OwnershipState?[graph.Blocks.Length];
        _uniqueInput = new BranchKey?[graph.Blocks.Length];
        _hasUniqueEntry = new bool[graph.Blocks.Length];
        _pending = new SortedSet<int>(graph.Blocks.Select(block => block.Ordinal));
        HasTry = ComputeLoopRanges();
    }

    /// <summary>Gets a value indicating whether the graph has a try region.</summary>
    public bool HasTry { get; }

    /// <summary>Gets the state at the end of the exit block, or null when no path reaches it.</summary>
    public OwnershipState? Exit { get; private set; }

    /// <summary>Walks the graph from its entry block to a fixed point.</summary>
    public void Run()
    {
        BasicBlock entry = _graph.Blocks[0];
        _inputs[entry.Ordinal] = _transfer.Initial();
        _worklist.Add(entry.Ordinal);
        RunCore();
    }

    /// <summary>Walks every reachable block again, after the walk to a fixed point, as CA2000's exception-path pass does.</summary>
    public void RunAgain()
    {
        foreach (BasicBlock block in _graph.Blocks.Where(block => block.Kind != BasicBlockKind.Entry))
        {
            _hasUniqueEntry[block.Ordinal] = true;
            _uniqueInput[block.Ordinal] = null;
            if (block.IsReachable)
            {
                _worklist.Add(block.Ordinal);
            }
            else
            {
                _pending.Add(block.Ordinal);
            }
        }

        RunCore(exceptionPass: true);
    }

    private static ControlFlowRegion? CatchStartedBy(BasicBlock block)
    {
        ControlFlowRegion? region = block.EnclosingRegion;
        if (region is null || region.FirstBlockOrdinal != block.Ordinal)
        {
            return null;
        }

        return region.Kind switch
        {
            ControlFlowRegionKind.Catch when region.EnclosingRegion?.Kind == ControlFlowRegionKind.TryAndCatch => region.EnclosingRegion,
            ControlFlowRegionKind.Filter when region.EnclosingRegion?.Kind == ControlFlowRegionKind.FilterAndHandler
                && region.EnclosingRegion.EnclosingRegion?.Kind == ControlFlowRegionKind.TryAndCatch => region.EnclosingRegion.EnclosingRegion,
            _ => null,
        };
    }

    private static ControlFlowRegion? InnermostStartedBy(BasicBlock block, ControlFlowRegionKind kind)
    {
        ControlFlowRegion? region = block.EnclosingRegion;
        if (region?.FirstBlockOrdinal != block.Ordinal)
        {
            return null;
        }

        while (region.Kind != kind)
        {
            region = region.EnclosingRegion;
            if (region?.FirstBlockOrdinal != block.Ordinal)
            {
                return null;
            }
        }

        return region;
    }

    private static ControlFlowRegion? ReachableCatch(ControlFlowRegion tryAndCatch, BasicBlock source)
    {
        ControlFlowRegion? handler = tryAndCatch.NestedRegions.FirstOrDefault(region => region.Kind is ControlFlowRegionKind.Catch or ControlFlowRegionKind.FilterAndHandler);
        return handler is null || source.Ordinal >= handler.FirstBlockOrdinal ? null : handler;
    }

    private static int MaxSuccessorOrdinal(BasicBlock block) =>
        System.Math.Max(block.FallThroughSuccessor?.Destination?.Ordinal ?? -1, block.ConditionalSuccessor?.Destination?.Ordinal ?? -1);

    private void RunCore(bool exceptionPass = false)
    {
        _unreachable.Clear();
        _unreachable.UnionWith(_graph.Blocks.Where(block => !block.IsReachable).Select(block => block.Ordinal));
        while (_worklist.Count > 0 || _pending.Count > 0)
        {
            if (_worklist.Count == 0)
            {
                _unreachable.UnionWith(_pending);
            }

            int ordinal = _worklist.Count > 0 ? _worklist.Min : _pending.Min;
            _worklist.Remove(ordinal);
            if (!DeferFinallyForCatches(ordinal))
            {
                ProcessBlock(_graph.Blocks[ordinal], exceptionPass);
            }
        }
    }

    private bool DeferFinallyForCatches(int ordinal)
    {
        if (_pending.Count == 0
            || InnermostStartedBy(_graph.Blocks[ordinal], ControlFlowRegionKind.Finally) is not { EnclosingRegion.Kind: ControlFlowRegionKind.TryAndFinally } finallyRegion)
        {
            return false;
        }

        ControlFlowRegion tryRegion = finallyRegion.EnclosingRegion!.NestedRegions[0];
        int[] catches = _pending
            .Where(pending => pending >= tryRegion.FirstBlockOrdinal && pending <= tryRegion.LastBlockOrdinal
                && InnermostStartedBy(_graph.Blocks[pending], ControlFlowRegionKind.Catch) is not null)
            .ToArray();
        if (catches.Length == 0)
        {
            return false;
        }

        _worklist.UnionWith(catches);
        _worklist.Add(ordinal);
        return true;
    }

    private void ProcessBlock(BasicBlock block, bool exceptionPass)
    {
        _pending.Remove(block.Ordinal);
        bool unreachable = _unreachable.Contains(block.Ordinal);
        OwnershipState input = _inputs[block.Ordinal] ?? StartInput(block, unreachable);
        _inputs[block.Ordinal] = input;
        if (block.EnclosingRegion is { Kind: ControlFlowRegionKind.Try, EnclosingRegion: { Kind: ControlFlowRegionKind.TryAndCatch } tryAndCatch }
            && tryAndCatch.FirstBlockOrdinal == block.Ordinal)
        {
            MergeIntoCatch(tryAndCatch, input, block);
        }

        OwnershipState output = _transfer.Flow(block, input.Clone(), block.IsReachable && !unreachable);
        if (block.Kind == BasicBlockKind.Exit)
        {
            Exit = output.Clone();
        }

        var successors = new HashSet<int>();
        foreach (FlowEdge edge in SuccessorsOf(block).ToArray())
        {
            FlowToSuccessor(block, edge, output, new BlockStatus(unreachable, exceptionPass), successors);
        }
    }

    private OwnershipState StartInput(BasicBlock block, bool unreachable)
    {
        if (unreachable && _infeasibleInputs.TryGetValue(block.Ordinal, out OwnershipState? infeasible))
        {
            _infeasibleInputs.Remove(block.Ordinal);
            return infeasible.Clone();
        }

        if (CatchStartedBy(block) is { } tryAndCatch && _catchInputs.TryGetValue(tryAndCatch, out OwnershipState? catchInput))
        {
            _hasUniqueEntry[block.Ordinal] = true;
            _uniqueInput[block.Ordinal] = null;
            return catchInput.Clone();
        }

        return _transfer.Initial();
    }

    private IEnumerable<FlowEdge> SuccessorsOf(BasicBlock block)
    {
        if (block.Kind == BasicBlockKind.Exit)
        {
            yield break;
        }

        if (_finallySuccessors.TryGetValue(block.Ordinal, out List<FlowBranch>? fromFinally))
        {
            foreach (FlowBranch branch in fromFinally)
            {
                yield return new FlowEdge(branch, null);
            }

            yield break;
        }

        yield return Adjusted(FlowBranch.Of(block.FallThroughSuccessor!));
        if (block.ConditionalSuccessor?.Destination is not null)
        {
            yield return Adjusted(FlowBranch.Of(block.ConditionalSuccessor));
        }
    }

    private FlowEdge Adjusted(FlowBranch branch) =>
        branch.FinallyRegions.IsEmpty
            ? new FlowEdge(branch, branch)
            : new FlowEdge(branch.IntoFinally(_graph.Blocks[branch.FinallyRegions[0].FirstBlockOrdinal]), branch);

    private void FlowToSuccessor(BasicBlock block, FlowEdge edge, OwnershipState output, BlockStatus status, HashSet<int> successors)
    {
        BranchOutcome outcome = _transfer.FlowBranch(block, edge.Branch, output.Clone());
        if (edge.Original is not null)
        {
            RecordFinallyAndCatch(edge.Original, outcome.State, block);
        }

        if (edge.Branch.Destination is not { } destination)
        {
            return;
        }

        if (status.ExceptionPass && destination.EnclosingRegion is { Kind: ControlFlowRegionKind.Try, EnclosingRegion: { Kind: ControlFlowRegionKind.TryAndFinally } tryAndFinally }
            && tryAndFinally.FirstBlockOrdinal == destination.Ordinal)
        {
            ControlFlowRegion finallyRegion = tryAndFinally.NestedRegions[1];
            _worklist.UnionWith(Enumerable.Range(finallyRegion.FirstBlockOrdinal, finallyRegion.LastBlockOrdinal - finallyRegion.FirstBlockOrdinal + 1));
        }

        OwnershipState input = outcome.State;
        _transfer.LeaveScopes(input, edge.Branch.LeavingLocals, edge.Branch.LeavingCaptures);
        bool backEdge = block.Ordinal >= destination.Ordinal;
        if (status.Unreachable && !_unreachable.Contains(destination.Ordinal))
        {
            return;
        }

        if (!outcome.Feasible)
        {
            _infeasibleInputs[destination.Ordinal] = _infeasibleInputs.TryGetValue(destination.Ordinal, out OwnershipState? existing)
                ? _transfer.Merge(existing, input)
                : input;
            return;
        }

        if (UpdateInput(block, destination, edge.Branch.Condition, input))
        {
            MarkLoop(destination, backEdge);
            if (successors.Add(destination.Ordinal))
            {
                _worklist.Add(destination.Ordinal);
            }
        }
    }

    private bool UpdateInput(BasicBlock block, BasicBlock destination, ControlFlowConditionKind condition, OwnershipState input)
    {
        OwnershipState? current = _inputs[destination.Ordinal];
        var key = new BranchKey(block.Ordinal, condition);
        bool needsMerge = current is not null && _hasUniqueEntry[destination.Ordinal]
            && (_uniqueInput[destination.Ordinal] is not { } unique || !unique.Equals(key));
        if (!needsMerge)
        {
            _inputs[destination.Ordinal] = input;
            _hasUniqueEntry[destination.Ordinal] = true;
            _uniqueInput[destination.Ordinal] = key;
            return true;
        }

        _uniqueInput[destination.Ordinal] = null;
        if (OwnershipState.AreEqual(current!, input))
        {
            return false;
        }

        OwnershipState merged = _transfer.Merge(current!, input);
        if (OwnershipState.AreEqual(current!, merged))
        {
            return false;
        }

        _inputs[destination.Ordinal] = merged;
        return true;
    }

    private void MarkLoop(BasicBlock destination, bool backEdge)
    {
        if (!backEdge || !_loopRanges.TryGetValue(destination.Ordinal, out int last))
        {
            return;
        }

        for (int ordinal = destination.Ordinal; ordinal <= last + 1 && ordinal < _uniqueInput.Length; ordinal++)
        {
            _hasUniqueEntry[ordinal] = true;
            _uniqueInput[ordinal] = null;
        }
    }

    private void RecordFinallyAndCatch(FlowBranch branch, OwnershipState state, BasicBlock source)
    {
        if (!branch.FinallyRegions.IsEmpty)
        {
            FlowBranch successor = branch.OutOfFinally();
            for (int index = branch.FinallyRegions.Length - 1; index >= 0; index--)
            {
                ControlFlowRegion finallyRegion = branch.FinallyRegions[index];
                AddFinallySuccessor(finallyRegion, successor);
                successor = FlowBranch.To(_graph.Blocks[finallyRegion.FirstBlockOrdinal]);
            }
        }

        foreach (ControlFlowRegion region in branch.LeavingRegions.Where(region => region.Kind == ControlFlowRegionKind.TryAndCatch))
        {
            if (!RouteCatchThroughFinally(branch, region, source) && MergeIntoCatch(region, state, source) is { } handler)
            {
                _worklist.Add(handler.FirstBlockOrdinal);
            }
        }
    }

    private bool RouteCatchThroughFinally(FlowBranch branch, ControlFlowRegion tryAndCatch, BasicBlock source)
    {
        if (branch.FinallyRegions.IsEmpty || ReachableCatch(tryAndCatch, source) is not { } handler)
        {
            return false;
        }

        for (int index = branch.FinallyRegions.Length - 1; index >= 0; index--)
        {
            ControlFlowRegion finallyRegion = branch.FinallyRegions[index];
            if (finallyRegion.LastBlockOrdinal < handler.FirstBlockOrdinal)
            {
                AddFinallySuccessor(finallyRegion, FlowBranch.To(_graph.Blocks[handler.FirstBlockOrdinal]));
                return true;
            }
        }

        return false;
    }

    private void AddFinallySuccessor(ControlFlowRegion finallyRegion, FlowBranch successor)
    {
        if (!_finallySuccessors.TryGetValue(finallyRegion.LastBlockOrdinal, out List<FlowBranch>? successors))
        {
            successors = new List<FlowBranch>();
            _finallySuccessors.Add(finallyRegion.LastBlockOrdinal, successors);
        }

        successors.Add(successor);
    }

    private ControlFlowRegion? MergeIntoCatch(ControlFlowRegion tryAndCatch, OwnershipState state, BasicBlock source)
    {
        if (ReachableCatch(tryAndCatch, source) is not { } handler)
        {
            return null;
        }

        int catchBlock = handler.FirstBlockOrdinal;
        if (_inputs[catchBlock] is { } existing)
        {
            if (OwnershipState.AreEqual(existing, state))
            {
                return null;
            }

            OwnershipState merged = _transfer.Merge(existing, state);
            if (OwnershipState.AreEqual(existing, merged))
            {
                return null;
            }

            _inputs[catchBlock] = merged;
            return handler;
        }

        _catchInputs[tryAndCatch] = _catchInputs.TryGetValue(tryAndCatch, out OwnershipState? pending) ? _transfer.Merge(pending, state) : state.Clone();
        return handler;
    }

    private bool ComputeLoopRanges()
    {
        bool hasTry = false;
        for (int ordinal = _graph.Blocks.Length - 1; ordinal > 0; ordinal--)
        {
            BasicBlock block = _graph.Blocks[ordinal];
            AddLoopRange(block.FallThroughSuccessor);
            AddLoopRange(block.ConditionalSuccessor);
            hasTry |= block.EnclosingRegion.Kind == ControlFlowRegionKind.Try;
        }

        return hasTry;
    }

    private void AddLoopRange(ControlFlowBranch? branch)
    {
        if (branch?.Destination is not { } destination || branch.Source.Ordinal < destination.Ordinal || _loopRanges.ContainsKey(destination.Ordinal))
        {
            return;
        }

        int last = System.Math.Max(MaxSuccessorOrdinal(destination), branch.Source.Ordinal);
        if (!branch.FinallyRegions.IsEmpty)
        {
            last = System.Math.Max(last, branch.FinallyRegions[branch.FinallyRegions.Length - 1].LastBlockOrdinal);
        }

        _loopRanges.Add(destination.Ordinal, last);
    }

    /// <summary>
    /// The branch a block's input came from, when it came from one branch only.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct BranchKey : IEquatable<BranchKey>
    {
        public BranchKey(int source, ControlFlowConditionKind condition)
        {
            Source = source;
            Condition = condition;
        }

        public int Source { get; }

        public ControlFlowConditionKind Condition { get; }

        public bool Equals(BranchKey other) => Source == other.Source && Condition == other.Condition;

        public override bool Equals(object? obj) => obj is BranchKey other && Equals(other);

        public override int GetHashCode() => (Source * 3) + (int)Condition;
    }

    /// <summary>
    /// Whether the block being walked is unreachable, and whether this is the exception-path pass.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct BlockStatus
    {
        public BlockStatus(bool unreachable, bool exceptionPass)
        {
            Unreachable = unreachable;
            ExceptionPass = exceptionPass;
        }

        public bool Unreachable { get; }

        public bool ExceptionPass { get; }
    }

    /// <summary>
    /// A successor edge, with the branch as the graph has it (before it was turned into its finally region).
    /// </summary>
    private sealed class FlowEdge
    {
        public FlowEdge(FlowBranch branch, FlowBranch? original)
        {
            Branch = branch;
            Original = original;
        }

        public FlowBranch Branch { get; }

        public FlowBranch? Original { get; }
    }
}
