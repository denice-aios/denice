// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// What each method of one compilation hands back to its caller, so a raw native value (<c>nint</c>, <c>nuint</c>, a
/// pointer) can be followed from a call to where the callee got it: the values it returns, and the values it writes to
/// its <c>out</c> and <c>ref</c> parameters. It also finds the implementations in this compilation of an interface,
/// abstract or virtual method, and the values the compilation passes to each parameter, so a value can be followed back
/// from a parameter to the callers that pass it. Complete at the compilation's end.
/// </summary>
internal sealed class MethodOutputs
{
    private readonly ConcurrentDictionary<ISymbol, ConcurrentQueue<IOperation>> _outputs = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<INamedTypeSymbol, bool> _types = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<IParameterSymbol, ConcurrentQueue<KeyValuePair<IOperation, INamedTypeSymbol>>> _arguments = new(SymbolEqualityComparer.Default);

    /// <summary>Gets the operation kinds <see cref="OnOperation"/> reads.</summary>
    public static OperationKind[] Kinds { get; } = { OperationKind.Return, OperationKind.SimpleAssignment, OperationKind.Argument };

    /// <summary>Returns whether the compilation declares a method's body, so its outputs can be read.</summary>
    /// <param name="method">The method.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool HasSource(IMethodSymbol method) => method.DeclaringSyntaxReferences.Length > 0 && !method.IsAbstract && !method.IsExtern;

    /// <summary>Returns the values the compilation passes to a parameter, each with the type whose code passes it.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <returns>The passed values.</returns>
    public IEnumerable<KeyValuePair<IOperation, INamedTypeSymbol>> ArgumentsFor(IParameterSymbol parameter) =>
        _arguments.TryGetValue(parameter.OriginalDefinition, out ConcurrentQueue<KeyValuePair<IOperation, INamedTypeSymbol>>? passed)
            ? passed
            : Enumerable.Empty<KeyValuePair<IOperation, INamedTypeSymbol>>();

    /// <summary>Records a type the compilation declares, for <see cref="ImplementationsOf"/>.</summary>
    /// <param name="type">The type.</param>
    public void AddType(INamedTypeSymbol type) => _types[type] = true;

    /// <summary>Records a value a method returns, writes to an out or ref parameter, or passes as an out argument through
    /// one of its own out parameters.</summary>
    /// <param name="operation">The return, assignment or argument.</param>
    /// <param name="containing">The method that contains it.</param>
    public void OnOperation(IOperation operation, ISymbol containing)
    {
        if (operation is IArgumentOperation { Parameter: { } passedTo } passed && containing.ContainingType is { } caller)
        {
            _arguments.GetOrAdd(passedTo.OriginalDefinition, _ => new ConcurrentQueue<KeyValuePair<IOperation, INamedTypeSymbol>>())
                .Enqueue(new KeyValuePair<IOperation, INamedTypeSymbol>(passed.Value, caller));
        }

        if (containing is not IMethodSymbol method || InsideFunction(operation))
        {
            return;
        }

        switch (operation)
        {
            case IReturnOperation { ReturnedValue: { } returned }:
                Add(method.OriginalDefinition, returned);
                break;
            case ISimpleAssignmentOperation { Target: IParameterReferenceOperation { Parameter.RefKind: RefKind.Out or RefKind.Ref } target } assignment:
                Add(target.Parameter.OriginalDefinition, assignment.Value);
                break;
            case IArgumentOperation { Parameter.RefKind: RefKind.Out, Value: IParameterReferenceOperation { Parameter.RefKind: RefKind.Out } target } argument:
                Add(target.Parameter.OriginalDefinition, argument);
                break;
        }
    }

    /// <summary>Returns what a method hands back: its returned values, or what it writes to one out or ref parameter.</summary>
    /// <param name="method">The method.</param>
    /// <param name="parameter">The out or ref parameter, or null for the returned value.</param>
    /// <returns>The values.</returns>
    public IEnumerable<IOperation> Of(IMethodSymbol method, IParameterSymbol? parameter) =>
        _outputs.TryGetValue(parameter?.OriginalDefinition ?? (ISymbol)method.OriginalDefinition, out ConcurrentQueue<IOperation>? values)
            ? values
            : Enumerable.Empty<IOperation>();

    /// <summary>Returns the implementations in this compilation of an interface, abstract or virtual method.</summary>
    /// <param name="method">The method.</param>
    /// <returns>The implementations with a body here.</returns>
    public IEnumerable<IMethodSymbol> ImplementationsOf(IMethodSymbol method)
    {
        IMethodSymbol definition = method.OriginalDefinition;
        foreach (INamedTypeSymbol type in _types.Keys)
        {
            if (definition.ContainingType.TypeKind == TypeKind.Interface)
            {
                if (type.FindImplementationForInterfaceMember(definition) is IMethodSymbol implementation && HasSource(implementation))
                {
                    yield return implementation;
                }

                continue;
            }

            foreach (IMethodSymbol candidate in type.GetMembers(definition.Name).OfType<IMethodSymbol>().Where(candidate => HasSource(candidate) && Overrides(candidate, definition)))
            {
                yield return candidate;
            }
        }
    }

    private static bool Overrides(IMethodSymbol candidate, IMethodSymbol definition)
    {
        for (IMethodSymbol? current = candidate.OverriddenMethod; current is not null; current = current.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, definition))
            {
                return true;
            }
        }

        return false;
    }

    // A return inside a lambda or local function hands its value to that function's caller, not the method's.
    private static bool InsideFunction(IOperation operation)
    {
        for (IOperation? current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                return true;
            }
        }

        return false;
    }

    private void Add(ISymbol key, IOperation value) => _outputs.GetOrAdd(key, _ => new ConcurrentQueue<IOperation>()).Enqueue(value);
}
