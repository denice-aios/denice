// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// What one DN0109 analysis of a method shares with every call it follows: the compilation's types, the options, the
/// control flow graphs of called methods, the graph each lambda belongs to, and where the method's <c>[Borrowed]</c>
/// parameters are disposed or handed to an <c>[Owned]</c> parameter.
/// </summary>
internal sealed class OwnershipRun
{
    private readonly Dictionary<IMethodSymbol, ControlFlowGraph?> _methodGraphs = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<IFlowAnonymousFunctionOperation, ControlFlowGraph> _lambdaOwners = new();
    private readonly Dictionary<IOperation, IParameterSymbol> _borrowedDisposals = new();
    private readonly Dictionary<IFieldSymbol, ObjectLocation> _fieldLocations = new(SymbolEqualityComparer.Default);

    /// <summary>Initializes a new instance of the <see cref="OwnershipRun"/> class.</summary>
    /// <param name="types">The compilation's types.</param>
    /// <param name="options">The options.</param>
    /// <param name="compilation">The compilation.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="trackedFields">The instance fields whose objects on entry are tracked (CA2213's dispose-method
    /// analysis); none for DN0109. With tracked fields, every method call that can be followed is followed: CA2000's
    /// rule of skipping, on paths without exceptions, a method that neither takes nor returns anything disposable is
    /// CA2000's own, not CA2213's.</param>
    public OwnershipRun(
        DisposalTypes types,
        OwnershipOptions options,
        Compilation compilation,
        CancellationToken cancellationToken,
        ImmutableHashSet<IFieldSymbol>? trackedFields = null)
    {
        Types = types;
        Options = options;
        Compilation = compilation;
        CancellationToken = cancellationToken;
        TrackedFields = trackedFields ?? ImmutableHashSet<IFieldSymbol>.Empty;
        SkipsCallsWithoutDisposables = TrackedFields.IsEmpty;
    }

    /// <summary>Gets the compilation's types.</summary>
    public DisposalTypes Types { get; }

    /// <summary>Gets the options.</summary>
    public OwnershipOptions Options { get; }

    /// <summary>Gets the compilation.</summary>
    public Compilation Compilation { get; }

    /// <summary>Gets the cancellation token.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>
    /// Gets the instance fields of the analyzed method's object whose values are tracked, and whose objects on entry
    /// start "not disposed", as CA2213's analysis of a Dispose method tracks them.
    /// </summary>
    public ImmutableHashSet<IFieldSymbol> TrackedFields { get; }

    /// <summary>
    /// Gets a value indicating whether, on paths without exceptions, a method that neither takes nor returns anything
    /// that may be disposable is not followed (CA2000's SkipInterproceduralAnalysis).
    /// </summary>
    public bool SkipsCallsWithoutDisposables { get; }

    /// <summary>Gets the object each tracked field held on entry, for the fields the analysis met.</summary>
    public IReadOnlyDictionary<IFieldSymbol, ObjectLocation> FieldLocations => _fieldLocations;

    /// <summary>
    /// Gets the operations, in the analyzed method, that dispose one of its <c>[Borrowed]</c> parameters or hand it to an
    /// <c>[Owned]</c> parameter, with the parameter.
    /// </summary>
    public IReadOnlyDictionary<IOperation, IParameterSymbol> BorrowedDisposals => _borrowedDisposals;

    /// <summary>Returns the control flow graph of a method's body, from the blocks an operation block action gets.</summary>
    /// <param name="blocks">The operation blocks.</param>
    /// <param name="graphOf">The context's graph of a block.</param>
    /// <returns>The graph, or null when the blocks hold no body.</returns>
    public static ControlFlowGraph? BodyGraphOf(ImmutableArray<IOperation> blocks, Func<IOperation, ControlFlowGraph> graphOf) =>
        blocks
            .Where(block => block is IMethodBodyOperation or IConstructorBodyOperation or IBlockOperation)
            .Select(graphOf)
            .FirstOrDefault();

    /// <summary>Returns whether a graph can be analyzed: CA2000 skips code with syntax errors or invalid operations.</summary>
    /// <param name="graph">The graph.</param>
    /// <returns><see langword="true"/> when it can.</returns>
    public static bool SupportsFlowAnalysis(ControlFlowGraph graph) =>
        graph.OriginalOperation.Kind is not (OperationKind.None or OperationKind.Attribute or OperationKind.ParameterInitializer)
        && !graph.OriginalOperation.Syntax.GetDiagnostics().Any(diagnostic => diagnostic.DefaultSeverity == DiagnosticSeverity.Error)
        && !graph.OriginalOperation.DescendantsAndSelf().Any(operation => operation is IInvalidOperation);

    /// <summary>Records the object a tracked field held on entry, the first time the analysis meets the field.</summary>
    /// <param name="field">The field.</param>
    /// <param name="location">The object.</param>
    /// <returns><see langword="true"/> when the field was not met before.</returns>
    public bool RecordFieldLocation(IFieldSymbol field, ObjectLocation location)
    {
        if (_fieldLocations.ContainsKey(field))
        {
            return false;
        }

        _fieldLocations.Add(field, location);
        return true;
    }

    /// <summary>Records that an operation disposes a <c>[Borrowed]</c> parameter or hands it to an <c>[Owned]</c> one.</summary>
    /// <param name="operation">The operation, in the analyzed method.</param>
    /// <param name="parameter">The parameter.</param>
    public void RecordBorrowedDisposal(IOperation operation, IParameterSymbol parameter) => _borrowedDisposals[operation] = parameter;

    /// <summary>Returns the control flow graph of a method of this compilation, or null when it has no body here.</summary>
    /// <param name="method">The method's original definition.</param>
    /// <returns>The graph, or null.</returns>
    public ControlFlowGraph? GraphOf(IMethodSymbol method)
    {
        if (!_methodGraphs.TryGetValue(method, out ControlFlowGraph? graph))
        {
            graph = BuildGraph(method);
            _methodGraphs.Add(method, graph);
        }

        return graph;
    }

    /// <summary>Returns the control flow graph of a lambda met earlier.</summary>
    /// <param name="lambda">The lambda.</param>
    /// <returns>The graph, or null.</returns>
    public ControlFlowGraph? GraphOf(IFlowAnonymousFunctionOperation lambda) =>
        _lambdaOwners.TryGetValue(lambda, out ControlFlowGraph? owner) ? owner.GetAnonymousFunctionControlFlowGraphInScope(lambda, CancellationToken) : null;

    /// <summary>Records the graph a lambda was met in, so a later call through a delegate can find its body.</summary>
    /// <param name="lambda">The lambda.</param>
    /// <param name="owner">The graph that holds it.</param>
    public void RecordLambda(IFlowAnonymousFunctionOperation lambda, ControlFlowGraph owner) => _lambdaOwners[lambda] = owner;

    private ControlFlowGraph? BuildGraph(IMethodSymbol method)
    {
        if (!SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, Compilation.Assembly))
        {
            return null;
        }

        foreach (SyntaxNode declaration in method.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(CancellationToken)))
        {
            SemanticModel model = Compilation.GetSemanticModel(declaration.SyntaxTree);
            IOperation? block = declaration.DescendantNodesAndSelf()
                .Select(node => model.GetOperation(node, CancellationToken))
                .FirstOrDefault(operation => operation is IBlockOperation);
            if (block is not null)
            {
                return EnclosingGraph(block);
            }
        }

        return null;
    }

    private ControlFlowGraph? EnclosingGraph(IOperation operation)
    {
        IOperation root = operation;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        return root switch
        {
            IMethodBodyOperation body => ControlFlowGraph.Create(body, CancellationToken),
            IConstructorBodyOperation body => ControlFlowGraph.Create(body, CancellationToken),
            IBlockOperation block => ControlFlowGraph.Create(block, CancellationToken),
            _ => null,
        };
    }
}
