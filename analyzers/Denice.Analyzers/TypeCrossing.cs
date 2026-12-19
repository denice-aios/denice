// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// A call from one Denice type to another: the one check the native owners report (DN0119) reads both kinds of crossing
/// with, a native value handed across (<see cref="NativeOwnerFacts.OfCrossing"/>) and a native name handed across
/// (<see cref="NativeNames"/>). A call into native code (<see cref="NativeThings.IsNativeCall"/>: a P/Invoke, or the Invoke
/// of a delegate marked <c>[UnmanagedFunctionPointer]</c>) is a native call, not a crossing.
/// </summary>
internal static class TypeCrossing
{
    /// <summary>Returns the type a call crosses from: the type it is written in, when the called method is not a native call
    /// and belongs to another Denice type.</summary>
    /// <param name="method">The called method.</param>
    /// <param name="containing">The symbol the call is written in.</param>
    /// <returns>The caller's type (its original definition), or null when the call is not a crossing.</returns>
    internal static INamedTypeSymbol? CallerOf(IMethodSymbol method, ISymbol containing)
    {
        INamedTypeSymbol? caller = containing as INamedTypeSymbol ?? containing.ContainingType;
        if (caller is null || method.ContainingType is null || NativeThings.IsNativeCall(method)
            || !ServiceType.IsDenice(method.ContainingType.ContainingAssembly)
            || SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, caller.OriginalDefinition))
        {
            return null;
        }

        return caller.OriginalDefinition;
    }
}
