// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// One body the compilation-wide ownership facts (<see cref="OwnershipFacts"/>) read: a method, constructor, accessor,
/// field or property initializer, lambda or local function, with what the ownership analysis' points-to phase
/// (<see cref="OwnershipAnalysis.FindPointsTo"/>) found in it: the objects each operation may be, what the body returns,
/// what it leaves in its <c>out</c> and <c>ref</c> parameters, and what it puts into each collection, array or tuple it
/// makes.
/// </summary>
internal sealed class OwnershipBody
{
    private readonly OwnershipResult _result;
    private Dictionary<ObjectLocation, List<IOperation>>? _contents;

    private OwnershipBody(OwnershipResult result, IMethodSymbol owner, ISymbol member)
    {
        _result = result;
        Owner = owner;
        Member = member;
    }

    /// <summary>Gets the method, lambda or local function the body belongs to (for an initializer, the constructor it
    /// runs in).</summary>
    public IMethodSymbol Owner { get; }

    /// <summary>Gets the member the body is declared in: the method, accessor, field or property that holds it.</summary>
    public ISymbol Member { get; }

    /// <summary>Gets the type whose code the body is.</summary>
    public INamedTypeSymbol Holder => Owner.ContainingType;

    /// <summary>Gets the objects the body returns, for a body that returns a value.</summary>
    public PointsTo? Returned => _result.Returned;

    /// <summary>Gets every operation of the body.</summary>
    public IEnumerable<IOperation> Operations =>
        _result.Graph.Blocks
            .SelectMany(block => block.BranchValue is null ? block.Operations : block.Operations.Append(block.BranchValue))
            .SelectMany(root => root.DescendantsAndSelf());

    /// <summary>Returns whether a call puts its arguments into the collection it is called on: a collection's add, or a
    /// queue's, stack's or list's <c>Enqueue</c>, <c>Push</c> or <c>Insert</c>.</summary>
    /// <param name="method">The method.</param>
    /// <param name="types">The compilation's types.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsPut(IMethodSymbol method, DisposalTypes types) =>
        types.IsCollectionAdd(method) || method.Name is "Enqueue" or "Push" or "Insert";

    /// <summary>Analyzes a body and the lambdas and local functions inside it.</summary>
    /// <param name="graph">The body's control flow graph.</param>
    /// <param name="owner">The method the body belongs to.</param>
    /// <param name="member">The member the body is declared in.</param>
    /// <param name="run">The run the analysis shares.</param>
    /// <returns>The body, then each lambda and local function inside it.</returns>
    public static IEnumerable<OwnershipBody> Analyze(ControlFlowGraph graph, IMethodSymbol owner, ISymbol member, OwnershipRun run) =>
        Analyze(graph, owner, member, run, new OwnershipState());

    /// <summary>Returns the values the body's own and captured variables may hold, merged over every write and read of
    /// them.</summary>
    /// <param name="captured">The values the bodies around this one give their variables.</param>
    /// <returns>The state.</returns>
    public OwnershipState CapturedVariables(OwnershipState captured)
    {
        OwnershipState state = captured.Clone();
        foreach (IOperation operation in Operations)
        {
            (ILocalSymbol? local, IOperation? held) = operation switch
            {
                ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } assignment => (target.Local, assignment.Value),
                ILocalReferenceOperation read => (read.Local, read),
                _ => ((ILocalSymbol?)null, (IOperation?)null),
            };
            if (local is null || held is null)
            {
                continue;
            }

            var identity = PointsTo.To(ObjectLocation.OfSymbol(local, local.Type, ImmutableStack<IOperation>.Empty), mayBeNull: false);
            FlowEntity variable = FlowEntity.ForVariable(local, local.Type, identity);
            PointsTo value = ValueOf(held);
            if (value.Kind == PointsToKind.Undefined)
            {
                continue;
            }

            state.Values[variable] = state.Values.TryGetValue(variable, out PointsTo? earlier) ? PointsTo.Merge(earlier, value) : value;
        }

        return state;
    }

    /// <summary>Returns the objects an operation of the body may be.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The objects, or unknown when the analysis did not reach it.</returns>
    public PointsTo ValueOf(IOperation operation) => _result.Values.TryGetValue(operation, out PointsTo? value) ? value : PointsTo.Unknown;

    /// <summary>Returns what the body leaves in one of its <c>out</c> or <c>ref</c> parameters at its exit.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <returns>The objects, or unknown.</returns>
    public PointsTo OutputOf(IParameterSymbol parameter)
    {
        var identity = PointsTo.To(ObjectLocation.OfSymbol(parameter, parameter.Type, ImmutableStack<IOperation>.Empty), mayBeNull: false);
        return _result.Exit.Values.TryGetValue(FlowEntity.ForVariable(parameter, parameter.Type, identity), out PointsTo? value) ? value : PointsTo.Unknown;
    }

    /// <summary>
    /// Returns what the body puts into a collection, array or tuple it made: the elements the creation lists, and the
    /// values the body adds to it (an <c>Add</c>, <c>Enqueue</c>, <c>Push</c> or <c>Insert</c>) or writes into its elements.
    /// </summary>
    /// <param name="made">The object the body made.</param>
    /// <param name="types">The compilation's types, for which calls add to a collection.</param>
    /// <returns>The operations whose values it holds.</returns>
    public IEnumerable<IOperation> ContentsOf(ObjectLocation made, DisposalTypes types)
    {
        _contents ??= IndexContents(types);
        IEnumerable<IOperation> listed = made.Creation switch
        {
            IArrayCreationOperation { Initializer: { } initializer } => initializer.ElementValues,
            ICollectionExpressionOperation collection => collection.Elements,
            ITupleOperation tuple => tuple.Elements,
            _ => Enumerable.Empty<IOperation>(),
        };
        return _contents.TryGetValue(made, out List<IOperation>? added) ? listed.Concat(added) : listed;
    }

    private static IEnumerable<OwnershipBody> Analyze(ControlFlowGraph graph, IMethodSymbol owner, ISymbol member, OwnershipRun run, OwnershipState captured)
    {
        if (!OwnershipRun.SupportsFlowAnalysis(graph))
        {
            yield break;
        }

        var body = new OwnershipBody(OwnershipAnalysis.FindPointsTo(run, new OwnershipFrame(graph, owner, captured)), owner, member);
        yield return body;

        // A lambda or local function reads the variables of the bodies around it: each may hold any value those bodies
        // give it.
        OwnershipState inner = body.CapturedVariables(captured);
        foreach (IMethodSymbol local in graph.LocalFunctions)
        {
            foreach (OwnershipBody nested in Analyze(graph.GetLocalFunctionControlFlowGraph(local, run.CancellationToken), local, member, run, inner))
            {
                yield return nested;
            }
        }

        foreach (IFlowAnonymousFunctionOperation lambda in body.Operations.OfType<IFlowAnonymousFunctionOperation>())
        {
            foreach (OwnershipBody nested in Analyze(graph.GetAnonymousFunctionControlFlowGraph(lambda, run.CancellationToken), lambda.Symbol, member, run, inner))
            {
                yield return nested;
            }
        }
    }

    private Dictionary<ObjectLocation, List<IOperation>> IndexContents(DisposalTypes types)
    {
        var contents = new Dictionary<ObjectLocation, List<IOperation>>();
        foreach (IOperation operation in Operations)
        {
            (IOperation? into, IEnumerable<IOperation> values) = operation switch
            {
                IInvocationOperation { Instance: { } instance } put when IsPut(put.TargetMethod, types) =>
                    (instance, put.Arguments.Select(argument => argument.Value).Where(value => value.Type is not { TypeKind: TypeKind.Delegate })),
                ISimpleAssignmentOperation { Target: IArrayElementReferenceOperation element } assignment => (element.ArrayReference, new[] { assignment.Value }),
                ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Arguments.IsEmpty: false, Instance: { } indexed } } assignment => (indexed, new[] { assignment.Value }),
                _ => ((IOperation?)null, Enumerable.Empty<IOperation>()),
            };
            if (into is null)
            {
                continue;
            }

            foreach (ObjectLocation location in ValueOf(into).Locations.Where(location => location.Creation is not null))
            {
                if (!contents.TryGetValue(location, out List<IOperation>? list))
                {
                    list = new List<IOperation>();
                    contents.Add(location, list);
                }

                list.AddRange(values);
            }
        }

        return contents;
    }
}
