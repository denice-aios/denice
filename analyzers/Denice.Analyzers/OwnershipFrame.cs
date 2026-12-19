// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// One method body DN0109's flow analysis runs over: the analyzed method itself, or a method, lambda or local function a
/// call in it reaches. A called body starts from its caller's state, with its parameters bound to the call's arguments.
/// </summary>
internal sealed class OwnershipFrame
{
    /// <summary>Initializes a new instance of the <see cref="OwnershipFrame"/> class for the analyzed method.</summary>
    /// <param name="graph">The method's control flow graph.</param>
    /// <param name="owner">The method.</param>
    public OwnershipFrame(ControlFlowGraph graph, IMethodSymbol owner)
    {
        Graph = graph;
        Owner = owner;
        CallStack = ImmutableStack<IOperation>.Empty;
        Callers = ImmutableList<IMethodSymbol>.Empty;
        Arguments = new Dictionary<IParameterSymbol, CallArgument>(SymbolEqualityComparer.Default);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OwnershipFrame"/> class for a lambda or local function analyzed on its
    /// own, starting from the values the variables it captures may hold.
    /// </summary>
    /// <param name="graph">The body's control flow graph.</param>
    /// <param name="owner">The lambda or local function.</param>
    /// <param name="captured">The state holding the captured variables' values.</param>
    public OwnershipFrame(ControlFlowGraph graph, IMethodSymbol owner, OwnershipState captured)
        : this(graph, owner)
    {
        InitialState = captured;
    }

    private OwnershipFrame(ControlFlowGraph graph, IMethodSymbol owner, OwnershipFrame caller, IOperation call, CallBinding binding)
    {
        Graph = graph;
        Owner = owner;
        CallStack = caller.CallStack.IsEmpty ? ImmutableStack.Create(call) : AppendInnermost(caller.CallStack, call);
        Callers = caller.Callers.Add(caller.Owner);
        InitialState = binding.State;
        Arguments = binding.Arguments;
        Instance = binding.Instance;
        IsCalled = true;
    }

    /// <summary>Gets the body's control flow graph.</summary>
    public ControlFlowGraph Graph { get; }

    /// <summary>Gets the method, lambda or local function.</summary>
    public IMethodSymbol Owner { get; }

    /// <summary>Gets the calls that lead to this body, outermost (the call in the analyzed method) on top.</summary>
    public ImmutableStack<IOperation> CallStack { get; }

    /// <summary>Gets the bodies the analysis is already inside, outermost first.</summary>
    public ImmutableList<IMethodSymbol> Callers { get; }

    /// <summary>Gets the state the body starts from, for a called body.</summary>
    public OwnershipState? InitialState { get; }

    /// <summary>Gets the arguments bound to the parameters, for a called body.</summary>
    public IReadOnlyDictionary<IParameterSymbol, CallArgument> Arguments { get; }

    /// <summary>Gets the instance the body runs on, for a called body: the receiver, or the caller's own instance for a
    /// lambda or local function.</summary>
    public CallInstance? Instance { get; }

    /// <summary>Gets a value indicating whether this body is reached through a call, rather than being the analyzed
    /// method.</summary>
    public bool IsCalled { get; }

    /// <summary>Makes the frame of a body a call in this one reaches.</summary>
    /// <param name="graph">The called body's graph.</param>
    /// <param name="owner">The called method, lambda or local function.</param>
    /// <param name="call">The calling operation.</param>
    /// <param name="binding">The state, arguments and instance the call passes.</param>
    /// <returns>The frame.</returns>
    public OwnershipFrame Call(ControlFlowGraph graph, IMethodSymbol owner, IOperation call, CallBinding binding) =>
        new(graph, owner, this, call, binding);

    private static ImmutableStack<IOperation> AppendInnermost(ImmutableStack<IOperation> stack, IOperation call)
    {
        // The stack keeps the outermost call on top; a deeper call goes to the bottom.
        var calls = new List<IOperation>(stack) { call };
        ImmutableStack<IOperation> result = ImmutableStack<IOperation>.Empty;
        for (int index = calls.Count - 1; index >= 0; index--)
        {
            result = result.Push(calls[index]);
        }

        return result;
    }
}
