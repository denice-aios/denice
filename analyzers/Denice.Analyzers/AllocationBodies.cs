// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// What DN0118 read in one compilation: each method's body, and each type's instance field and property initializers,
/// which every constructor that does not chain to another of its own runs. Static initializers run once, on a type's first
/// use: a one-time allocation, which the rule allows, so they are not kept.
/// </summary>
internal sealed class AllocationBodies
{
    /// <summary>Gets each method's facts, by the method it is known by.</summary>
    internal ConcurrentDictionary<IMethodSymbol, IReadOnlyList<AllocationFact>> Methods { get; } = new(SymbolEqualityComparer.Default);

    /// <summary>Gets each type's instance field and property initializers' facts.</summary>
    internal ConcurrentDictionary<INamedTypeSymbol, ConcurrentQueue<AllocationFact>> InstanceInitializers { get; } = new(SymbolEqualityComparer.Default);

    /// <summary>Keeps an instance initializer's facts with its type's; a static one's are not kept.</summary>
    /// <param name="member">The field or property initialized.</param>
    /// <param name="facts">Its initializer's facts.</param>
    internal void AddInitializer(ISymbol member, IEnumerable<AllocationFact> facts)
    {
        if (member.IsStatic)
        {
            return;
        }

        ConcurrentQueue<AllocationFact> kept = InstanceInitializers.GetOrAdd(member.ContainingType.OriginalDefinition, _ => new ConcurrentQueue<AllocationFact>());
        foreach (AllocationFact fact in facts)
        {
            kept.Enqueue(fact);
        }
    }
}
