// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// What DN0118 read in one compilation: each method's body, and each type's field and property initializers, the static
/// ones (run with the type's static constructor, once, when the type is first used) apart from the instance ones (run by
/// every constructor that does not chain to another of its own).
/// </summary>
internal sealed class AllocationBodies
{
    /// <summary>Gets each method's facts, by the method it is known by.</summary>
    internal ConcurrentDictionary<IMethodSymbol, IReadOnlyList<AllocationFact>> Methods { get; } = new(SymbolEqualityComparer.Default);

    /// <summary>Gets each type's static field and property initializers' facts.</summary>
    internal ConcurrentDictionary<INamedTypeSymbol, ConcurrentQueue<AllocationFact>> StaticInitializers { get; } = new(SymbolEqualityComparer.Default);

    /// <summary>Gets each type's instance field and property initializers' facts.</summary>
    internal ConcurrentDictionary<INamedTypeSymbol, ConcurrentQueue<AllocationFact>> InstanceInitializers { get; } = new(SymbolEqualityComparer.Default);

    /// <summary>Keeps an initializer's facts with its type's.</summary>
    /// <param name="member">The field or property initialized.</param>
    /// <param name="facts">Its initializer's facts.</param>
    internal void AddInitializer(ISymbol member, IEnumerable<AllocationFact> facts)
    {
        ConcurrentDictionary<INamedTypeSymbol, ConcurrentQueue<AllocationFact>> kind = member.IsStatic ? StaticInitializers : InstanceInitializers;
        ConcurrentQueue<AllocationFact> kept = kind.GetOrAdd(member.ContainingType.OriginalDefinition, _ => new ConcurrentQueue<AllocationFact>());
        foreach (AllocationFact fact in facts)
        {
            kept.Enqueue(fact);
        }
    }
}
