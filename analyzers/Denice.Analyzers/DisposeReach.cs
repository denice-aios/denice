// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Which methods of a type run as part of its <c>Dispose</c>, for the native-value confinement rule (DN0113): its
/// <c>Dispose</c> and <c>DisposeAsync</c> methods (with or without the <c>bool</c>), its finalizer, and every method of the
/// same type they call, directly or through others. Gathered over one compilation; complete at its end.
/// </summary>
internal sealed class DisposeReach
{
    private readonly ConcurrentDictionary<ISymbol, ConcurrentDictionary<ISymbol, bool>> _calls = new(SymbolEqualityComparer.Default);

    /// <summary>Records a call one method of a type makes to another method of the same type.</summary>
    /// <param name="call">The invocation.</param>
    /// <param name="containing">The method that makes it.</param>
    public void OnCall(IInvocationOperation call, ISymbol containing)
    {
        IMethodSymbol callee = call.TargetMethod.OriginalDefinition;
        if (containing is IMethodSymbol caller && SymbolEqualityComparer.Default.Equals(caller.ContainingType?.OriginalDefinition, callee.ContainingType?.OriginalDefinition))
        {
            _calls.GetOrAdd(caller.OriginalDefinition, _ => new ConcurrentDictionary<ISymbol, bool>(SymbolEqualityComparer.Default))[callee] = true;
        }
    }

    /// <summary>Returns whether a method runs as part of its type's <c>Dispose</c>. Call at the compilation's end.</summary>
    /// <param name="method">The method.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool RunsInDispose(ISymbol method)
    {
        if (method.ContainingType is not { } type)
        {
            return false;
        }

        var reached = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<ISymbol>(type.GetMembers().OfType<IMethodSymbol>().Where(IsDispose));
        while (pending.Count > 0)
        {
            ISymbol current = pending.Pop();
            if (!reached.Add(current))
            {
                continue;
            }

            if (_calls.TryGetValue(current, out ConcurrentDictionary<ISymbol, bool>? callees))
            {
                foreach (ISymbol callee in callees.Keys)
                {
                    pending.Push(callee);
                }
            }
        }

        return reached.Contains(method.OriginalDefinition);
    }

    private static bool IsDispose(IMethodSymbol method) =>
        method.MethodKind == MethodKind.Destructor || method.Name is "Dispose" or "DisposeAsync"
        || method.ExplicitInterfaceImplementations.Any(implemented => implemented.Name is "Dispose" or "DisposeAsync");
}
