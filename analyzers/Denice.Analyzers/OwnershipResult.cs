// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// What DN0109's flow analysis of one body found: the states at its exit on normal and on exception paths, the state
/// at exceptions it lets out, what it returns, and the objects each of its operations may be.
/// </summary>
internal sealed class OwnershipResult
{
    /// <summary>Initializes a new instance of the <see cref="OwnershipResult"/> class.</summary>
    /// <param name="graph">The body's graph.</param>
    /// <param name="exit">The state at the exit on normal paths.</param>
    /// <param name="returned">The objects the body returns, for a body that returns a value.</param>
    /// <param name="values">The objects each operation may be.</param>
    /// <param name="taskResults">The objects a task the body made or saw completes with.</param>
    public OwnershipResult(
        ControlFlowGraph graph,
        OwnershipState exit,
        PointsTo? returned,
        IReadOnlyDictionary<IOperation, PointsTo> values,
        IReadOnlyDictionary<PointsTo, PointsTo> taskResults)
    {
        Graph = graph;
        Exit = exit;
        Returned = returned;
        Values = values;
        TaskResults = taskResults;
    }

    /// <summary>Gets the body's graph.</summary>
    public ControlFlowGraph Graph { get; }

    /// <summary>Gets the state at the exit on normal paths.</summary>
    public OwnershipState Exit { get; }

    /// <summary>Gets the objects the body returns, for a body that returns a value.</summary>
    public PointsTo? Returned { get; }

    /// <summary>Gets the objects each operation may be.</summary>
    public IReadOnlyDictionary<IOperation, PointsTo> Values { get; }

    /// <summary>Gets the objects a task the body made or saw completes with.</summary>
    public IReadOnlyDictionary<PointsTo, PointsTo> TaskResults { get; }

    /// <summary>Gets or sets the state at the exit when exception paths are checked.</summary>
    public OwnershipState? ExceptionExit { get; set; }

    /// <summary>Gets or sets the merged state at exceptions the body lets out.</summary>
    public OwnershipState? UnhandledExit { get; set; }

    /// <summary>Gets or sets the states at each exception the body lets out.</summary>
    public IReadOnlyDictionary<PendingThrow, OwnershipState>? Unhandled { get; set; }

    /// <summary>Gets or sets the results of the calls the body followed, by calling operation.</summary>
    public IReadOnlyDictionary<IOperation, OwnershipResult> Calls { get; set; } = new Dictionary<IOperation, OwnershipResult>();

    /// <summary>Gets or sets the objects each operation carries out of the method, found by the points-to phase.</summary>
    public IReadOnlyDictionary<IOperation, HashSet<ObjectLocation>> Escapes { get; set; } = new Dictionary<IOperation, HashSet<ObjectLocation>>();

    /// <summary>Gets or sets the objects each returned value carries out of the method, found by the points-to phase.</summary>
    public IReadOnlyDictionary<IOperation, HashSet<ObjectLocation>> ReturnEscapes { get; set; } = new Dictionary<IOperation, HashSet<ObjectLocation>>();

    /// <summary>Gets or sets the objects each <c>ref</c> or <c>out</c> parameter carries out of the method on exit.</summary>
    public IReadOnlyDictionary<FlowEntity, HashSet<ObjectLocation>> EntityEscapes { get; set; } = new Dictionary<FlowEntity, HashSet<ObjectLocation>>();

    /// <summary>Gets or sets what each null check at a branch is known to evaluate to.</summary>
    public IReadOnlyDictionary<IOperation, PredicateKind> Predicates { get; set; } = new Dictionary<IOperation, PredicateKind>();

    /// <summary>Gets or sets whether each block, by ordinal, was reached from the entry.</summary>
    public IReadOnlyDictionary<int, bool> Reachable { get; set; } = new Dictionary<int, bool>();

    /// <summary>Gets or sets the parameters' objects on entry, for the analyzed method.</summary>
    public IReadOnlyDictionary<IParameterSymbol, PointsTo>? ParametersOnEntry { get; set; }
}
